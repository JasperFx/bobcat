using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Bobcat.Generators;

[Generator]
public class BobcatGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // 3c. Collect calls to [BobcatStep] helpers (issue #110). Each one becomes an interceptor
        //     that reports the step as it runs — the only way a step declared OUTSIDE the test
        //     body, on a shared helper, can report progress without the test being edited.
        //     Binding is the cost here, and a spec project has a few hundred thousand invocations of
        //     which a few thousand are steps. So the syntax pass binds nothing: it hands every call
        //     site on, and StepCallCandidates binds only the ones whose NAME a step could answer to.
        var projectingAssertions = context.AnalyzerConfigOptionsProvider
            .Select((config, _) => ProjectedAssertions.Enabled(config));

        var stepCalls = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => node is InvocationExpressionSyntax,
                transform: (ctx, _) => (InvocationExpressionSyntax)ctx.Node)
            .Collect()
            .Combine(projectingAssertions)
            .Combine(context.CompilationProvider)
            .SelectMany((input, ct) => StepCallCandidates.Extract(input.Left.Left, input.Right, input.Left.Right, ct))
            .WithTrackingName("StepCalls");

        // bobcat#552: a planned step names its helper only where this Bobcat runtime's PlannedStep can carry it
        var planCarriesHelper = context.CompilationProvider.Select((compilation, _) =>
            compilation.GetTypeByMetadataName("Bobcat.PlannedStep")?.GetMembers("Helper").Length > 0);

        context.RegisterSourceOutput(
            stepCalls.Collect().Combine(context.AnalyzerConfigOptionsProvider).Combine(context.ParseOptionsProvider).Combine(planCarriesHelper),
            (spc, combined) =>
        {
            var (input, carriesHelper) = combined;
            var ((extracted, config), parseOptions) = input;

            // Projected assertions are opt-in per PROJECT: extracted always (a transform cannot see
            // MSBuild properties), kept only when the project asked for them. Off, a suite behaves
            // exactly as it did — every Shouldly call throws where it always threw.
            var calls = ProjectedAssertions.Enabled(config)
                ? extracted
                : extracted.Where(c => !c.IsProjectedAssertion).ToImmutableArray();

            if (calls.Length == 0) return;

            // Reported once per (method, placeholder) rather than once per call site: the mistake
            // is in the attribute, and a helper called from forty tests would otherwise bury the
            // build in forty copies of one warning.
            var reported = new HashSet<string>();
            foreach (var call in calls)
            {
                foreach (var placeholder in call.UnknownPlaceholders)
                {
                    if (!reported.Add(call.DeclaringType + "." + call.MethodName + "/" + placeholder)) continue;

                    var parameters = call.ParameterNames.Count == 0
                        ? " (it takes none)"
                        : " (it takes " + string.Join(", ", call.ParameterNames) + ")";

                    spc.ReportDiagnostic(Diagnostic.Create(
                        Diagnostics.UnknownStepPlaceholder,
                        call.Location ?? Microsoft.CodeAnalysis.Location.None,
                        call.MethodName, placeholder, parameters));
                }
            }

            // bobcat#535. A step the interceptor cannot reach gets no interceptor, and one BOBCAT039 per
            // method at its declaration instead of a CS0122 per call site in a generated file.
            foreach (var call in calls.Where(c => c.Inaccessible != null))
            {
                if (!reported.Add(call.DeclaringType + "." + call.MethodName + "/inaccessible")) continue;

                spc.ReportDiagnostic(Diagnostic.Create(
                    Diagnostics.InaccessibleStep,
                    call.Declaration ?? call.Location ?? Microsoft.CodeAnalysis.Location.None,
                    call.MethodName, call.Inaccessible));
            }

            calls = calls.Where(c => c.Inaccessible == null).ToImmutableArray();
            if (calls.Length == 0) return;

            // bobcat#484. Without the opt-in every interceptor below is a CS9137 in a generated file,
            // one per call site, and a project that gets the build to go green some other way (the
            // generator missing, or this error suppressed) has helpers that run as plain method calls:
            // no step opens, and a SpecAssert inside one has nothing to report to. One error, at the
            // first call site, that says which line to add, instead of a wall of CS9137s.
            if (!DeclaredValues.InterceptorsEnabled(parseOptions))
            {
                var first = calls
                    .Where(c => c.Location != null)
                    .OrderBy(c => c.Location!.SourceTree?.FilePath, StringComparer.Ordinal)
                    .ThenBy(c => c.Location!.SourceSpan.Start)
                    .FirstOrDefault();

                spc.ReportDiagnostic(Diagnostic.Create(
                    Diagnostics.InterceptorsNotEnabled,
                    first?.Location ?? Microsoft.CodeAnalysis.Location.None,
                    calls.Length,
                    calls.Length == 1 ? "" : "s"));
                return;
            }

            // Numbered before either output: the interceptor writes each call's ordinal into the
            // recorder, and the plan is the list that ordinal indexes into. They have to agree.
            StepInterceptors.EndRegions(calls);
            StepInterceptors.Number(calls);

            spc.AddSource("BobcatStepInterceptors.g.cs", StepInterceptors.Emit(calls));

            // The plan a projected test's grammar calls make up (preview, and the grey steps a
            // stopped scenario never reached). Only when some call site sits in a projected test —
            // a suite using [BobcatStep] helpers outside one gains no initializer.
            if (StepInterceptors.HasPlan(calls))
            {
                spc.AddSource("BobcatPlannedSteps.g.cs", StepInterceptors.EmitPlan(calls, carriesHelper));
            }
        });

        // 3c-vi. bobcat#552: the vocabulary catalogue `bobcat vocabulary` prints -- every step helper the
        //        project can call, its own and its references', with how often the project calls each --
        //        and BOBCAT046 for one of its own that nothing calls. Only for a compilation with test
        //        methods in it: a shared vocabulary's helpers are called from the projects that reference it.
        var vocabulary = context.CompilationProvider.Select((compilation, ct) =>
        {
            // A generator that throws emits nothing at all, interceptors included, and a suite with no
            // interceptors records no steps and passes. A listing is never worth that: a defect in reading
            // the catalogue costs the catalogue.
            VocabularyCatalogue.Catalogue catalogue;
            try
            {
                catalogue = VocabularyCatalogue.Read(compilation, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                catalogue = new VocabularyCatalogue.Catalogue();
            }

            return (Catalogue: catalogue,
                Suite: compilation.AssemblyName ?? "Bobcat",
                RuntimeVisible: compilation.GetTypeByMetadataName(VocabularyCatalogue.RuntimeTypeName) != null);
        });

        context.RegisterSourceOutput(vocabulary, (spc, input) =>
        {
            var catalogue = input.Catalogue;
            if (catalogue.TestMethods == 0 || catalogue.Helpers.Count == 0) return;

            foreach (var helper in VocabularyCatalogue.Unused(catalogue))
            {
                spc.ReportDiagnostic(Diagnostic.Create(
                    Diagnostics.UnusedStepHelper, helper.Declaration, helper.Method, helper.ToString()));
            }

            if (input.RuntimeVisible)
                spc.AddSource("BobcatVocabulary.g.cs", VocabularyCatalogue.Emit(VocabularyCatalogue.Json(catalogue, input.Suite)));
        });

        // 3c''. `var theOrderId = Guid.NewGuid();` in a test names that value theOrderId in the spec
        var declaredValues = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => DeclaredValues.IsCandidate(node),
                transform: DeclaredValues.Extract)
            .WithTrackingName("DeclaredValues")
            .Where(d => d != null)
            .Select((d, _) => d!);

        // Only where the project opted Bobcat.Generated into interceptors (buildTransitive does it for a
        // package reference). A plain analyzer reference has not, and an interceptor there is a hard
        // CS9137 — so the names quietly fall back to the learned ones instead.
        context.RegisterSourceOutput(declaredValues.Collect().Combine(context.ParseOptionsProvider), (spc, pair) =>
        {
            var (declarations, parseOptions) = pair;
            if (declarations.Length > 0 && DeclaredValues.InterceptorsEnabled(parseOptions))
                spc.AddSource("BobcatDeclaredValues.g.cs", DeclaredValues.Emit(declarations));
        });

        // 3c'. BOBCAT032 (bobcat#415, #420): a constant table, or a constant Specified<T>.With
        //      path, whose columns do not name members of the type it is about.
        var tableCalls = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => TableCallChecks.IsCandidate(node),
                transform: TableCallChecks.Extract)
            .WithTrackingName("TableCalls")
            .Where(f => f != null)
            .Select((f, _) => f!);

        context.RegisterSourceOutput(tableCalls, (spc, findings) =>
        {
            foreach (var finding in findings)
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.UnknownTableColumn, finding.Location, finding.Message));
        });

        // 3c'''. bobcat#570: a [BobcatExamples] table checked against the theory's parameters. A column
        //        naming no parameter is BOBCAT032, like any other stale column; a table the runtime would
        //        refuse for any other reason is BOBCAT042.
        var exampleTables = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => InlineExamples.IsCandidate(node),
                transform: InlineExamples.Check)
            .WithTrackingName("ExampleTables")
            .Where(f => f != null)
            .Select((f, _) => f!);

        context.RegisterSourceOutput(exampleTables, (spc, findings) =>
        {
            foreach (var (location, problem) in findings)
            {
                spc.ReportDiagnostic(Diagnostic.Create(
                    problem.UnknownColumn ? Diagnostics.UnknownTableColumn : Diagnostics.UnreadableExamples,
                    location, problem.Message));
            }
        });

        // 3c-v. bobcat#554 (the BOBCAT030 replacement): a constant table passed to a step that hands it on to
        //       TableRunner.Run / BuildRows<T>, checked against the row method or T at the call site. A column
        //       binding to nothing is BOBCAT032; anything else the runtime would refuse, BOBCAT042.
        var forwardedTables = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => ForwardedTables.IsCandidate(node),
                transform: ForwardedTables.Check)
            .WithTrackingName("ForwardedTables")
            .Where(f => f != null)
            .Select((f, _) => f!);

        context.RegisterSourceOutput(forwardedTables, (spc, findings) =>
        {
            foreach (var (location, problem) in findings)
            {
                spc.ReportDiagnostic(Diagnostic.Create(
                    problem.UnknownColumn ? Diagnostics.UnknownTableColumn : Diagnostics.UnreadableExamples,
                    location, problem.Message));
            }
        });

        // 3f'. BOBCAT043 (bobcat#623): a Task-returning step called as a statement and never awaited, whose
        //      assertion runs unobserved. CS4014 says so only inside an async method, and only as a warning
        //      nobody connects to a false green.
        var unawaitedSteps = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => UnawaitedSteps.IsCandidate(node),
                transform: UnawaitedSteps.Check)
            .WithTrackingName("UnawaitedSteps")
            .Where(f => f != null)
            .Select((f, _) => f!.Value);

        context.RegisterSourceOutput(unawaitedSteps, (spc, finding) =>
            spc.ReportDiagnostic(Diagnostic.Create(
                Diagnostics.UnawaitedStep, finding.Location, finding.Method, finding.ReturnType)));

        // 3f''. BOBCAT048 (bobcat#987): a step called from a specification class's constructor or
        //       InitializeAsync, which runs before the scenario opens, so it is in no specification and a
        //       wrong SpecAssert inside it fails nothing.
        var setupSteps = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => SetupSteps.IsCandidate(node),
                transform: SetupSteps.Check)
            .WithTrackingName("SetupSteps")
            .Where(f => f != null)
            .Select((f, _) => f!.Value);

        context.RegisterSourceOutput(setupSteps, (spc, finding) =>
            spc.ReportDiagnostic(Diagnostic.Create(
                Diagnostics.StepInSetup, finding.Location, finding.Method, finding.Setup)));

        // 3f'''. BOBCAT049 (bobcat#1026): a class with tests of its own whose [BobcatFeature] is only on a base class,
        //        so its specifications run but are missing from the preview, the manifest and the Event Model.
        var inheritedFeatures = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => InheritedFeatures.IsCandidate(node),
                transform: InheritedFeatures.Check)
            .WithTrackingName("InheritedFeatures")
            .Where(f => f != null)
            .Select((f, _) => f!.Value);

        context.RegisterSourceOutput(inheritedFeatures, (spc, finding) =>
            spc.ReportDiagnostic(Diagnostic.Create(
                Diagnostics.FeatureOnlyInherited, finding.Location, finding.Class, finding.Base, finding.Title)));

        // 3c''''. BOBCAT044 (bobcat#624): a member check the runtime cannot read as one assertion on one
        //         member (chained Shouldly, mostly), refused at the lambda instead of thrown at run time.
        var memberChecks = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => MemberCheckShapes.IsCandidate(node),
                transform: MemberCheckShapes.Check)
            .WithTrackingName("MemberChecks")
            .Where(f => f != null)
            .Select((f, _) => f!);

        context.RegisterSourceOutput(memberChecks, (spc, findings) =>
        {
            foreach (var (location, message) in findings)
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.UnreadableMemberCheck, location, message));
        });

        // 3f''. BOBCAT047 (bobcat#967): a [StepText] placeholder naming nothing the method has, where it is declared
        var stepTexts = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => ReviewSteps.IsStepTextCandidate(node),
                transform: ReviewSteps.CheckStepText)
            .WithTrackingName("StepTexts")
            .Where(f => f != null)
            .Select((f, _) => f!);

        context.RegisterSourceOutput(stepTexts, (spc, findings) =>
        {
            foreach (var (location, method, placeholder, parameters) in findings)
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.UnknownStepTextPlaceholder, location, method, placeholder, parameters));
        });

        // 3f. BOBCAT034 (bobcat#462): an [EventModelRole] / [EventModelTrigger] naming no parameter of
        //     the vocabulary method it decorates, caught where the vocabulary is declared
        var roleSources = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => ProjectedRoles.IsDeclarationCandidate(node),
                transform: ProjectedRoles.CheckDeclaration)
            .WithTrackingName("RoleSources")
            .Where(f => f != null)
            .Select((f, _) => f!);

        context.RegisterSourceOutput(roleSources, (spc, findings) =>
        {
            foreach (var finding in findings)
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.UnknownRoleSource, finding.Location, finding.Message));
        });

        // 3e. bobcat#449: each [BobcatFeature] test and the command or slice it exercises, as JasperFx
        //     specification bindings, so the specs join the Event Model by command type with no
        //     LinksToSpecification in the definition (jasperfx#995)
        var specBindings = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => SpecificationManifest.IsCandidate(node),
                transform: SpecificationManifest.Extract)
            .WithTrackingName("SpecBindings")
            .Where(f => f != null)
            .Select((f, _) => f!);

        // bobcat#462: ResolvedTypes rides the descriptor only where this JasperFx has the property
        var bindingContractVisible = context.CompilationProvider.Select((compilation, _) =>
        {
            var descriptor = compilation.GetTypeByMetadataName(SpecificationManifest.GateTypeName);
            var visible = descriptor != null
                          && compilation.GetTypeByMetadataName(SpecificationManifest.ManifestAttributeName) != null;
            return (Visible: visible,
                CarriesResolvedTypes: visible && descriptor!.GetMembers("ResolvedTypes").Length > 0,
                // bobcat#861: and Body only on JasperFx 3.18+ (jasperfx#1300)
                CarriesBody: visible && descriptor!.GetMembers("Body").Length > 0,
                // bobcat#575: and the claimed rule only on JasperFx 3.19+ (jasperfx#1307)
                CarriesRule: visible && descriptor!.GetMembers("Rule").Length > 0);
        });

        context.RegisterSourceOutput(specBindings.Collect().Combine(bindingContractVisible), (spc, pair) =>
        {
            var (features, contract) = pair;
            if (!contract.Visible || features.Length == 0) return;
            spc.AddSource("BobcatSpecificationBindings.g.cs", SpecificationManifest.Emit(features, contract.CarriesResolvedTypes, contract.CarriesBody, contract.CarriesRule));
        });

        // 3d. Collect [BobcatFeature] classes whose test bodies declare their steps as marker
        //     comments (issue #110). Comments are erased by the compiler, so unlike every other
        //     authoring style this one cannot be recorded as it executes — the syntax tree is the
        //     only place the information exists, and a module initializer carries it to runtime.
        var markedSpecs = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => node is ClassDeclarationSyntax cds && cds.AttributeLists.Count > 0,
                transform: MarkerCommentSpecs.Extract)
            .WithTrackingName("MarkedSpecs")
            .Where(s => s != null)
            .Select((s, _) => s!);

        // 3e. The specifications a concrete class inherits from a shared test base (bobcat#600),
        //     possibly compiled into another assembly, each bound under the subclass's identity.
        var inheritedSpecs = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => InheritedSpecs.IsCandidate(node),
                transform: InheritedSpecs.Extract)
            .WithTrackingName("InheritedSpecs")
            .Where(s => s != null)
            .Select((s, _) => s!);

        var skipOverrides = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (node, _) => node is MethodDeclarationSyntax { AttributeLists.Count: > 0 },
                transform: InheritedSpecs.SkipOverride)
            .WithTrackingName("SkipOverrides")
            .Where(x => x != null)
            .Select((x, _) => x!);

        context.RegisterSourceOutput(skipOverrides, (spc, where) =>
            spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.InheritedSpecOverriddenWithFact, where)));

        var allSpecs = markedSpecs.Collect()
            .Combine(inheritedSpecs.Collect())
            .Select((pair, _) => pair.Left.AddRange(pair.Right));

        context.RegisterSourceOutput(
            allSpecs.Combine(context.CompilationProvider).Combine(context.AnalyzerConfigOptionsProvider),
            (spc, input) =>
            {
                var ((specs, compilation), config) = input;
                if (!MarkerCommentSpecs.HasAnything(specs) && !SpecReviewEmitter.HasAnything(specs)) return;

                // The compilation is combined in only to name the test framework (issue #391):
                // a projected suite is filtered by ITS framework's spelling, so a listing has to
                // say which one owns the process rather than leaving a reader to assume.
                // bobcat#573: each identity's Event Model coordinates, folded by the same calls the
                // descriptor is, so `bobcat run --slice` and the platform traits agree with the model.
                // Pattern inference follows this JasperFx's contract where there is one, so a Query is
                // a Query only where the model can say so; with no JasperFx at all there is no model to
                // disagree with and the full vocabulary applies.
                var hostsModel = compilation.GetTypeByMetadataName(EventModelEmitter.GateTypeName) != null;
                var contract = hostsModel
                    ? new EventModelEmitter.Contract
                    {
                        Query = compilation.GetTypeByMetadataName("JasperFx.Events.EventModeling.SlicePattern")?.GetMembers("Query").Length > 0
                    }
                    : EventModelEmitter.Contract.Latest;

                var framework = MarkerCommentSpecs.FrameworkOf(compilation);
                var coordinates = EventModelEmitter.Coordinates(specs, contract);

                if (MarkerCommentSpecs.HasAnything(specs))
                    spc.AddSource("BobcatDeclaredSteps.g.cs", MarkerCommentSpecs.Emit(specs, framework, coordinates));

                // bobcat#967: every specification as a reviewer reads it, readable from the dll with nothing run
                if (SpecReviewEmitter.HasAnything(specs))
                {
                    config.GlobalOptions.TryGetValue("build_property.MSBuildProjectDirectory", out var projectDirectory);
                    spc.AddSource("BobcatSpecReview.g.cs", SpecReviewEmitter.Emit(SpecReviewEmitter.Json(
                        specs, compilation.AssemblyName ?? "", framework,
                        string.IsNullOrWhiteSpace(projectDirectory) ? null : projectDirectory, coordinates)));
                }
            });

        // 4. Marker-comment specs feed the Event Model too (issue #324): they are emitted on their
        //    own branch above for the runtime narrative, but their [BobcatSlice] binding and the
        //    roles their bodies state (bobcat#462) have to reach the Event Model, which is
        //    assembled here against the compilation.
        var modelInputs = markedSpecs.Collect().Combine(inheritedSpecs.Collect()).Combine(context.CompilationProvider);

        context.RegisterSourceOutput(modelInputs, (spc, pair) =>
        {
            var ((marked, inherited), compilation) = pair;

            // Reported whether or not this compilation can host an Event Model descriptor: a
            // [BobcatSlice] that names two slices, or names one as a string where a type exists, is
            // wrong either way (issue #324).
            foreach (var spec in marked)
            {
                foreach (var problem in spec.Problems)
                {
                    var descriptor = problem.Id switch
                    {
                        "RecordsNothing" => Diagnostics.SpecRecordsNothing,
                        "ProseKeyword" => Diagnostics.ProseReadAsComment,
                        "UnresolvedRoute" => Diagnostics.UnresolvedTriggerRoute,
                        "WrappedAct" => Diagnostics.UnstampedActWrapper,
                        _ => problem.IsError ? Diagnostics.SliceBindingConflict : Diagnostics.PreferSliceType
                    };

                    spc.ReportDiagnostic(Diagnostic.Create(
                        descriptor,
                        problem.Where ?? Microsoft.CodeAnalysis.Location.None,
                        problem.Message));
                }
            }

            // bobcat#489. Two specifications under one identity are one specification to everything
            // keyed on it, so it is refused here, the one place that sees every test in the
            // compilation. Reported at EACH claimant, naming the others, so whichever file the author
            // has open says what it collides with.
            foreach (var duplicate in MarkerCommentSpecs.DuplicateIdentities(marked.Concat(inherited)))
            {
                foreach (var claim in duplicate.Claims)
                {
                    var others = duplicate.Claims.Where(x => !ReferenceEquals(x, claim)).ToList();

                    spc.ReportDiagnostic(Diagnostic.Create(
                        Diagnostics.DuplicateSpecIdentity,
                        claim.Where ?? Microsoft.CodeAnalysis.Location.None,
                        others.Select(x => x.Where).Where(x => x is not null).Cast<Microsoft.CodeAnalysis.Location>(),
                        duplicate.Identity,
                        string.Join(", ", others.Select(x => x.Describe())),
                        duplicate.Fix));
                }
            }

            // Issue #106. Only emit Event Modeling descriptors where the consuming compilation can
            // actually host them. A type probe rather than an assembly-name check: JasperFx.Events
            // 2.53.0 shipped an early, incompatible sketch of this namespace, so "the assembly is
            // referenced" and "the shape emitted against exists" are different questions.
            if (compilation.GetTypeByMetadataName(EventModelEmitter.GateTypeName) == null) return;

            var slices = new Dictionary<string, EventModelEmitter.SliceModel>();
            var omissions = EventModelEmitter.Collect(marked, slices);

            // bobcat#615: a specification that reaches no slice says so -- but only in a suite that models
            // something, so an ordinary projected suite with no Event Model is not told about every test
            if (slices.Count > 0)
            {
                foreach (var omission in omissions)
                {
                    spc.ReportDiagnostic(Diagnostic.Create(
                        Diagnostics.SpecOffTheModel,
                        omission.Scenario.Where ?? Microsoft.CodeAnalysis.Location.None,
                        omission.Identity,
                        omission.Reason));
                }
            }

            // One IEventModelDefinitionSource per assembly, after every spec has contributed.
            // Emitted only when there is at least one slice: an empty source would register a
            // model with no slices and show up in a host's discovery as a blank canvas.
            if (slices.Count > 0)
            {
                spc.AddSource(
                    "BobcatEventModelSource.g.cs",
                    EventModelEmitter.EmitSource(
                        compilation.AssemblyName ?? "Bobcat",
                        eventModelNameOf(compilation),
                        slices.Values.ToList(),
                        new EventModelEmitter.Contract
                        {
                            Query = compilation.GetTypeByMetadataName("JasperFx.Events.EventModeling.SlicePattern")?.GetMembers("Query").Length > 0,
                            RouteName = compilation.GetTypeByMetadataName("JasperFx.Events.EventModeling.PublisherOrigin")?.GetMembers("HttpRouteName").Length > 0,
                            Bridge = compilation.GetTypeByMetadataName(EventModelEmitter.BridgeTypeName) != null,
                            Body = compilation.GetTypeByMetadataName("JasperFx.Events.EventModeling.SpecificationDescriptor")?.GetMembers("Body").Length > 0,
                            Rule = compilation.GetTypeByMetadataName("JasperFx.Events.EventModeling.SpecificationDescriptor")?.GetMembers("Rule").Length > 0,
                        }));
            }
        });
    }

    /// <summary>
    /// The model name declared by an assembly-level <c>[EventModelName("…")]</c>, or null for the
    /// assembly-name default. Matched by simple name like every other Bobcat attribute, because the
    /// netstandard2.0 generator references no runtime assembly. Upstream merges descriptors by model
    /// name, so this is how a spec assembly's slices land on the same model as the service's
    /// Wolverine-derived chains (issue #172).
    /// </summary>
    private static string? eventModelNameOf(Compilation compilation)
    {
        foreach (var attribute in compilation.Assembly.GetAttributes())
        {
            if (attribute.AttributeClass?.Name != "EventModelNameAttribute") continue;
            if (attribute.ConstructorArguments.Length == 1 &&
                attribute.ConstructorArguments[0].Value is string name &&
                name.Length > 0)
            {
                return name;
            }
        }

        return null;
    }
}

internal static class Diagnostics
{
    /// <summary>
    /// bobcat#928: the public page every BOBCAT diagnostic links to. Each id has its own section, anchored by the
    /// lower-cased id, which ends with the callout naming the AI skill that covers it. A diagnostic links only to
    /// this page, never to the skill itself. <c>DiagnosticHelpLinkTests</c> checks every descriptor against it.
    /// </summary>
    public const string DocsPage = "https://bobcat.jasperfx.net/diagnostics";

    /// <summary>The help link for <paramref name="id"/>: its section on <see cref="DocsPage"/>.</summary>
    public static string HelpLink(string id) => DocsPage + "#" + id.ToLowerInvariant();

    // Ids are never renumbered or reused; the next new one is BOBCAT050 (049 is bobcat#1026's, 048 is bobcat#987's, 047 is bobcat#967's, 040 is bobcat#610's, 041 bobcat#615's, 042 bobcat#570's, 043 bobcat#623's, 044 bobcat#624's, 045 bobcat#681's, 046 bobcat#552's). BOBCAT001-022, 030, 031 and 035 belonged to the Gherkin
    // lane and were retired with it (bobcat#471); 025/026 went with the spec-ownership manifest
    // (issue #406); 033 is an MSBuild warning (buildTransitive/Bobcat.Generators.targets). A
    // diagnostic id a consumer has suppressed or searched for must keep meaning one thing.
    /// <summary>
    /// A <c>[BobcatStep]</c> template placeholder that names no parameter of the method
    /// (issue #339). Numbered from 027 deliberately: 023 and 024 are the slice-attribute
    /// diagnostics, and 025/026 are retired — they belonged to the <c>*.spec-ownership.yaml</c>
    /// manifest, which went with the curated authoring surface (issue #406). Neither number is
    /// reused: a diagnostic id a consumer has suppressed or searched for must keep meaning one
    /// thing.
    /// </summary>
    /// <remarks>
    /// Before #339 a placeholder survived for two different reasons — the argument was not a
    /// literal, or the name was wrong — and both looked identical on the canvas. Now the first
    /// binds at run time, so a surviving placeholder can only be the second, and it is worth
    /// saying out loud: nothing will ever fill it, and the step renders as a template forever.
    /// A warning rather than an error, because the step still records and the text still reads.
    /// </remarks>
    public static readonly DiagnosticDescriptor UnknownStepPlaceholder = new(
        "BOBCAT027",
        "Step template names no parameter",
        "Step attribute on '{0}' has the placeholder '{{{1}}}', but the method has no parameter named " +
        "'{1}'{2}. Nothing can fill it, so the step renders as '{{{1}}}'.",
        "Bobcat",
        DiagnosticSeverity.Warning,
        true,
        helpLinkUri: HelpLink("BOBCAT027"));

    /// <summary>
    /// A <c>[BobcatFeature]</c> class that never opens a recording (issue #379).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>ScenarioRecorder.Step</c> is null-conditional on the ambient recording, and only
    /// <c>[BobcatScenario]</c> opens one. Without it every step — a <c>[BobcatStep]</c>
    /// interceptor's and a marker comment's alike — records into <c>NoStep.Instance</c>, and the
    /// suite passes having produced no specification whatsoever.
    /// </para>
    /// <para>
    /// This is the third time the projected lane has been wired but not working, and the tell was
    /// identical every time: a green suite, a clean build, and no signal anywhere. The other two —
    /// 73 of 95 step texts rendering as raw placeholders (#339) and the scaffolder naming a base
    /// type the release had deleted (#376) — were both found by a human reading generated output
    /// weeks later. Nothing about a run can report this one, because a suite that records nothing
    /// is indistinguishable at run time from a suite with nothing to record. The compiler is the
    /// only place that can see it, which is why it is here rather than in the runtime.
    /// </para>
    /// <para>
    /// A warning, not an error: a hand-written adapter may open the scenario itself, and this
    /// matches by attribute name rather than by symbol so it also fires in a compilation that
    /// references no adapter at all.
    /// </para>
    /// </remarks>
    public static readonly DiagnosticDescriptor SpecRecordsNothing = new(
        "BOBCAT028",
        "Marked spec records no steps",
        "{0}",
        "Bobcat",
        DiagnosticSeverity.Warning,
        true,
        helpLinkUri: HelpLink("BOBCAT028"));

    /// <summary>
    /// A comment that opens with <c>And</c> or <c>But</c> where no narrative is open: ordinary prose,
    /// reported so the author is never left wondering where their step went.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The rule it explains exists because English sentences begin "And …" and "But …" constantly, and
    /// a comment in a test body is overwhelmingly NOT a step. A keyword that can only continue a
    /// narrative must not be able to start one — otherwise switching the marker lane on silently turns
    /// a note to a reader into a specification step, and wraps the real steps underneath it.
    /// </para>
    /// <para>
    /// <b>Info, not a warning.</b> The overwhelmingly common case is that the comment really is prose
    /// and everything is fine; a warning would train people to ignore it. It is here for the one
    /// author who meant a step and cannot see why it is missing.
    /// </para>
    /// </remarks>
    public static readonly DiagnosticDescriptor ProseReadAsComment = new(
        "BOBCAT029",
        "Comment read as prose, not a step",
        "{0}",
        "Bobcat",
        DiagnosticSeverity.Info,
        true,
        helpLinkUri: HelpLink("BOBCAT029"));

    /// <summary>
    /// A table column, or a partial object's member path, that names no member of the type it is about
    /// (bobcat#415, bobcat#420). Checked wherever the type and the text are both known at compile
    /// time: a constant table passed to a property check, a set verification,
    /// <c>PartialObjects.FromTable</c>, and a constant <c>Specified&lt;T&gt;.With</c> path. A stale column is always a broken spec, so this
    /// is an error rather than the <c>invalid</c> cell the next run would show.
    /// </summary>
    public static readonly DiagnosticDescriptor UnknownTableColumn = new(
        "BOBCAT032",
        "A table column does not match the type",
        "{0}",
        "Bobcat",
        DiagnosticSeverity.Error,
        true,
        helpLinkUri: HelpLink("BOBCAT032"));

    /// <summary>
    /// bobcat#500: a projected specification's HTTP act passes a <c>Route</c> / <c>RouteName</c> argument the
    /// generator cannot turn into a route — a helper call or a variable, a route name no endpoint attribute
    /// declares (a minimal API's <c>.WithName</c>), or no route at all.
    /// </summary>
    /// <remarks>
    /// Info, because the slice is still right: its trigger kind is stamped and only the route is missing. It is
    /// here so a missing route is never silent — before it, an interpolated route and a helper call both
    /// quietly left the canvas without one.
    /// </remarks>
    public static readonly DiagnosticDescriptor UnresolvedTriggerRoute = new(
        "BOBCAT038",
        "An HTTP act's route cannot be known at compile time",
        "{0}",
        "Bobcat",
        DiagnosticSeverity.Info,
        true,
        helpLinkUri: HelpLink("BOBCAT038"));

    /// <summary>
    /// bobcat#462: an <c>[EventModelRole]</c>'s <c>From</c>, or an <c>[EventModelTrigger]</c>'s <c>Route</c> or
    /// <c>RouteName</c> (bobcat#500), names no parameter of the method it is on. Reported where the vocabulary is
    /// DECLARED, because at a call site in another assembly the mistake is only a role silently never stamped.
    /// </summary>
    public static readonly DiagnosticDescriptor UnknownRoleSource = new(
        "BOBCAT034",
        "An Event Model role names no parameter of its method",
        "{0}",
        "Bobcat",
        DiagnosticSeverity.Error,
        true,
        helpLinkUri: HelpLink("BOBCAT034"));

    /// <summary>
    /// bobcat#489: two projected tests in one compilation resolve to the same <c>{Feature}/{Scenario}</c>
    /// identity -- same-named methods in two classes bound to one feature, or two method names that
    /// read as the same sentence.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>An error, because nothing downstream can tell them apart.</b> Filtering by identity runs both
    /// or the wrong one, the resident runner's binding keeps one, the flake/duration ledger and Stoat's
    /// per-spec history merge two histories into one, and the Event Model lists one specification where
    /// there are two. The symptom when it was found was none of those: an unrelated test failed after a
    /// new test happened to take an existing one's name.
    /// </para>
    /// <para>
    /// Compared ordinally on the identity string the generator emits, through the same
    /// <c>MarkerSpecNaming</c> derivation, so it agrees with <c>SpecIdentity</c> at run time by
    /// construction. The run-time half -- identities the compiler cannot see together, such as specs
    /// in two assemblies, or this error suppressed -- is reported when the spec manifest is written.
    /// </para>
    /// </remarks>
    public static readonly DiagnosticDescriptor DuplicateSpecIdentity = new(
        "BOBCAT036",
        "Two projected specifications share one spec identity",
        "The spec identity '{0}' is also claimed by {1}. Identity filtering, the resident runner, the " +
        "flake/duration ledger and the Event Model would treat them as one specification. {2}",
        "Bobcat",
        DiagnosticSeverity.Error,
        true,
        helpLinkUri: HelpLink("BOBCAT036"));

    /// <summary>
    /// bobcat#484: the compilation has step-helper calls (or projected assertions) to intercept, but the
    /// project never opted <c>Bobcat.Generated</c> into C# interceptors.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The <c>Bobcat.Generators</c> package sets <c>InterceptorsNamespaces</c> from its
    /// <c>buildTransitive</c> props. A <c>ProjectReference</c> analyzer, the way this repository's own
    /// tests and samples consume the generator, takes no build assets, so it gets the generator and not
    /// the opt-in. What that cost used to be a CS9137 per call site in a generated file, and a project
    /// that silenced it some other way ran every <c>[Given]</c>/<c>[When]</c>/<c>[Then]</c> helper as an
    /// ordinary method call: no step, so a <c>SpecAssert</c> wrong landed nowhere and the spec passed.
    /// </para>
    /// <para>
    /// <b>An error, because the check cannot be wrong.</b> It reads the same parse option the compiler
    /// enforces (<c>InterceptorsNamespaces</c> or <c>InterceptorsPreviewNamespaces</c> arrive as
    /// <c>/features:</c>), and it only fires where interceptors would otherwise have been emitted and
    /// failed to compile. A project with nothing to intercept never sees it. Reported once, at the first
    /// call site, and no interceptor is emitted alongside it.
    /// </para>
    /// </remarks>
    public static readonly DiagnosticDescriptor InterceptorsNotEnabled = new(
        "BOBCAT037",
        "Bobcat's interceptors are not enabled in this project",
        "This project has {0} Bobcat step call{1} to intercept, but interceptors are not enabled for the " +
        "Bobcat.Generated namespace, so no step would record and a SpecAssert inside a step helper would report " +
        "to nothing. Add <InterceptorsNamespaces>$(InterceptorsNamespaces);Bobcat.Generated</InterceptorsNamespaces> " +
        "to the project. The Bobcat.Generators package does this for you; a ProjectReference to the generator " +
        "does not, so import its buildTransitive/Bobcat.Generators.props instead.",
        "Bobcat",
        DiagnosticSeverity.Error,
        true,
        helpLinkUri: HelpLink("BOBCAT037"));

    /// <summary>
    /// bobcat#535: a step helper the generated interceptor cannot call — <c>protected</c>, <c>private</c>, or
    /// declared on a type the assembly cannot reach. An error for BOBCAT037's reason: left unintercepted the
    /// helper opens no step, so a <c>SpecAssert</c> inside it reports to nothing.
    /// </summary>
    public static readonly DiagnosticDescriptor InaccessibleStep = new(
        "BOBCAT039",
        "Step helper is not accessible to Bobcat's interceptor",
        "Step helper '{0}' is {1}, so Bobcat's generated interceptor cannot call it and its calls would record no " +
        "step. Make it public or internal.",
        "Bobcat",
        DiagnosticSeverity.Error,
        true,
        helpLinkUri: HelpLink("BOBCAT039"));

    /// <summary>
    /// bobcat#600: an override of an inherited <c>[BobcatSpec]</c>/<c>[BobcatTheory]</c> test carries a
    /// different test attribute, usually <c>[Fact(Skip = "…")]</c> to skip one subclass's copy.
    /// </summary>
    /// <remarks>
    /// xUnit inherits the base method's <c>[BobcatSpec]</c>, so the override has two Fact-derived
    /// attributes and xUnit fails it at run time ("has multiple [Fact]-derived attributes") rather than
    /// skipping it. An error, because that run-time failure is certain; the fix is to keep the attribute
    /// family, <c>[BobcatSpec(Skip = "…")]</c>.
    /// </remarks>
    public static readonly DiagnosticDescriptor InheritedSpecOverriddenWithFact = new(
        "BOBCAT040",
        "An override of an inherited [BobcatSpec] test carries another test attribute",
        "This override inherits [BobcatSpec] from the method it overrides, so with this test attribute too xUnit " +
        "sees two Fact-derived attributes and fails the test at run time instead of running or skipping it. " +
        "Use [BobcatSpec(Skip = \"...\")] (or [BobcatTheory(...)]) on the override instead.",
        "Bobcat",
        DiagnosticSeverity.Error,
        true,
        helpLinkUri: HelpLink("BOBCAT040"));

    /// <summary>
    /// bobcat#615: a projected specification in a suite that models slices reaches none of them — a
    /// <c>[BobcatSpec]</c> with no binding and no role-stamped vocabulary, one whose only stated types are documents,
    /// or an unbound one whose feature's other unbound specifications make different acts, where its own act (a query,
    /// or an act naming no command) has no slice it could be put on without a guess.
    /// </summary>
    /// <remarks>
    /// Info, because nothing is wrong with the test: it runs and reports as before. Before it, such a spec was
    /// silently absent from the model, or folded with unrelated specs into one invented slice named after the feature.
    /// </remarks>
    public static readonly DiagnosticDescriptor SpecOffTheModel = new(
        "BOBCAT041",
        "A projected specification reaches no Event Model slice",
        "The specification '{0}' is on no Event Model slice: {1}. Bind it to the slice it describes with " +
        "[BobcatSpec(typeof(TheCommandOrReadModel))] or [BobcatSpec(SliceName = \"...\")].",
        "Bobcat",
        DiagnosticSeverity.Info,
        true,
        helpLinkUri: HelpLink("BOBCAT041"));

    /// <summary>
    /// A constant table the runtime would refuse. bobcat#570: a <c>[BobcatExamples]</c> table — a parameter with
    /// no column and no default, a column given twice, a row with the wrong number of cells, no rows at all, or a
    /// cell its parameter's type cannot read (an enum value no member names, a number that does not parse,
    /// <c>NULL</c> for a non-nullable value type). bobcat#554: a constant table a step hands to
    /// <c>TableRunner.Run</c> or <c>BuildRows&lt;T&gt;</c> — a row-method parameter with no column and no default,
    /// a row too short to reach one, or a cell its parameter's (or member's) type cannot read. An error, because
    /// each fails the spec before the row runs. A column naming nothing is BOBCAT032, like every other stale column.
    /// </summary>
    public static readonly DiagnosticDescriptor UnreadableExamples = new(
        "BOBCAT042",
        "A constant table does not fit what reads it",
        "{0}",
        "Bobcat",
        DiagnosticSeverity.Error,
        true,
        helpLinkUri: HelpLink("BOBCAT042"));

    /// <summary>
    /// bobcat#623: a step (or Event Model vocabulary method) returning a <c>Task</c>, called as a statement and
    /// never awaited. Its assertion runs unobserved, possibly after the scenario closed, so a failure in it never
    /// fails the test.
    /// </summary>
    /// <remarks>
    /// A warning rather than an error because the compiler cannot prove the Task is never observed (a test may
    /// wait on it some other way), but the shape is almost always a forgotten <c>await</c>: CS4014 reports it only
    /// inside an <c>async</c> method, and <c>await</c> on a synchronous step is CS4008, so an author cannot simply
    /// await every step.
    /// </remarks>
    public static readonly DiagnosticDescriptor UnawaitedStep = new(
        "BOBCAT043",
        "A Task-returning step is not awaited",
        "'{0}' returns {1} and is not awaited, so its step runs unobserved: it may finish after the scenario has " +
        "closed, and a failure in it never fails the test. Add 'await' (and make the test async).",
        "Bobcat",
        DiagnosticSeverity.Warning,
        true,
        helpLinkUri: HelpLink("BOBCAT043"));

    /// <summary>
    /// bobcat#624: a member check (<c>Specify&lt;T&gt;(x =&gt; ...)</c>, <c>.Check(x =&gt; ...)</c>) that is not one
    /// assertion on one member path: chained Shouldly such as
    /// <c>x =&gt; x.Lines.ShouldHaveSingleItem().Sku.ShouldBe("A")</c>, an assertion on the object itself, or
    /// one comparing two members. An error, because the runtime refuses every one of them with an
    /// exception that ends the test before anything is gathered.
    /// </summary>
    public static readonly DiagnosticDescriptor UnreadableMemberCheck = new(
        "BOBCAT044",
        "A member check is not one assertion on one member",
        "{0}",
        "Bobcat",
        DiagnosticSeverity.Error,
        true,
        helpLinkUri: HelpLink("BOBCAT044"));

    /// <summary>
    /// bobcat#681: a projected specification's act is a project's own helper — <c>WhenPosted(object command, string
    /// url)</c> wrapping <c>WhenActing</c> — that declares no Event Model role, so the act is found by reading the
    /// helper's body, but what it sends and how it reaches the application stop at its parameters.
    /// </summary>
    /// <remarks>
    /// Info, because the generator already did the best it can: the call is the act (before, the act vanished and a
    /// spec that only asserted afterwards made a View slice), and its command is the slice binding's type when the
    /// call passes one. The trigger cannot be recovered without the helper's attributes, and the fix is two lines.
    /// </remarks>
    public static readonly DiagnosticDescriptor UnstampedActWrapper = new(
        "BOBCAT045",
        "A specification's act goes through a helper that declares no Event Model role",
        "{0}",
        "Bobcat",
        DiagnosticSeverity.Info,
        true,
        helpLinkUri: HelpLink("BOBCAT045"));

    /// <summary>
    /// bobcat#552 (design/bdd-tools-comparison.md, C9): a step helper declared in this compilation that nothing
    /// in it references -- no call, no method group, no <c>nameof</c>, not even its name in a string.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Info, and only for the project's own helpers.</b> A vocabulary grows a helper at a time, and one
    /// nobody calls is still read by everyone choosing a step -- an agent most of all, which is how a suite
    /// ends up with three spellings of one sentence. Nothing is wrong with the build, so it never fails one.
    /// A helper from a referenced assembly is never reported: a shared vocabulary is there to be chosen from.
    /// </para>
    /// <para>
    /// Reported only in a compilation that declares test methods, so a vocabulary library does not have
    /// every helper flagged in its own build, and never for a test method, an abstract method, an
    /// interface implementation or a method carrying another library's attribute (a runner's hook),
    /// which are reached without a reference this compilation can see.
    /// </para>
    /// </remarks>
    public static readonly DiagnosticDescriptor UnusedStepHelper = new(
        "BOBCAT046",
        "A step helper is declared and never called",
        "Step helper '{0}' ({1}) is declared in this project and nothing in it calls it. Use it or remove it: " +
        "an unused helper is still read by everyone choosing a step. 'bobcat vocabulary --usage' lists every " +
        "helper with its calls.",
        "Bobcat",
        DiagnosticSeverity.Info,
        true,
        helpLinkUri: HelpLink("BOBCAT046"));

    /// <summary>
    /// bobcat#967: a <c>[StepText]</c> placeholder that names neither a parameter nor a type parameter of the
    /// vocabulary method it is on. Reported where the vocabulary is declared, as BOBCAT034 is for a role, because
    /// that is where the mistake is: every spec calling the method reviews with the placeholder left in.
    /// </summary>
    public static readonly DiagnosticDescriptor UnknownStepTextPlaceholder = new(
        "BOBCAT047",
        "[StepText] names no parameter",
        "[StepText] on '{0}' has the placeholder '{{{1}}}', but the method has no parameter or type parameter named " +
        "'{1}'{2}. Nothing can fill it, so every specification calling '{0}' reviews with '{{{1}}}' in its text.",
        "Bobcat",
        DiagnosticSeverity.Warning,
        true,
        helpLinkUri: HelpLink("BOBCAT047"));

    /// <summary>
    /// bobcat#987: a step called from a specification class's own setup. The scenario isn't open yet, so the
    /// step is recorded nowhere and a wrong <c>SpecAssert</c> inside it fails nothing.
    /// </summary>
    /// <remarks>
    /// A warning rather than an error, because an arrangement that only throws when it fails still works
    /// there: the specification is the poorer for it, but no build has to stop.
    /// </remarks>
    public static readonly DiagnosticDescriptor StepInSetup = new(
        "BOBCAT048",
        "A step is called from a specification's setup",
        "The step '{0}' is called from {1}, which runs before the specification starts. The step is missing from " +
        "the specification, and a failed SpecAssert in it doesn't fail the test. Call it from the test instead: a " +
        "[Given] helper on the first line of each test that needs it.",
        "Bobcat",
        DiagnosticSeverity.Warning,
        true,
        helpLinkUri: HelpLink("BOBCAT048"));

    /// <summary>
    /// bobcat#1026: a class with test methods of its own that inherits <c>[BobcatFeature]</c> from a base class without
    /// carrying <c>[BobcatFeature]</c> or <c>[BobcatRule]</c> itself. Its specifications run and pass, because the
    /// runtime records the class as a feature, but nothing at compile time lists them: they are missing from
    /// <c>bobcat preview</c>, the spec manifest and the Event Model.
    /// </summary>
    /// <remarks>
    /// A warning, and the attribute stays uninherited: inheriting it would move the identity of every subclass of a
    /// shared test base (bobcat#600). The fix names the base's title, which is what adding the attribute keeps.
    /// </remarks>
    public static readonly DiagnosticDescriptor FeatureOnlyInherited = new(
        "BOBCAT049",
        "A specification class inherits [BobcatFeature] without carrying it",
        "'{0}' has tests of its own and inherits [BobcatFeature] from '{1}', but the attribute isn't inherited. Its " +
        "specifications run, but they are missing from bobcat preview, the spec manifest and the Event Model. Add " +
        "[BobcatRule(\"...\")] to '{0}' if its tests illustrate one rule of the feature \"{2}\", or " +
        "[BobcatFeature(\"{2}\")] to make them part of that feature without one.",
        "Bobcat",
        DiagnosticSeverity.Warning,
        true,
        helpLinkUri: HelpLink("BOBCAT049"));

    public static readonly DiagnosticDescriptor SliceBindingConflict = new(
        "BOBCAT023",
        "[BobcatSlice] names two different slices",
        "{0}",
        "Bobcat",
        DiagnosticSeverity.Error,
        true,
        helpLinkUri: HelpLink("BOBCAT023"));

    public static readonly DiagnosticDescriptor PreferSliceType = new(
        "BOBCAT024",
        "Prefer SliceType over a literal SliceName",
        "{0}",
        "Bobcat",
        DiagnosticSeverity.Warning,
        true,
        helpLinkUri: HelpLink("BOBCAT024"));
}
