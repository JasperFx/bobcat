using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using Nuke.Common;
using Nuke.Common.IO;
using Nuke.Common.Tools.DotNet;
using Serilog;
using static Nuke.Common.Tools.DotNet.DotNetTasks;

// The Bobcat.Ui package smoke, `./build.sh UiPackageSmoke` (bobcat#871), which ui-smoke.yml runs
// after UiSmoke.
//
// Bobcat.Ui is a package another ASP.NET Core host composes. Everything in the repository uses it
// as a project, so this is the one place it is used the way a consumer uses it: packed with its
// page embedded (EmbedFrontend=true, as the Pack target packs it), put in a feed of its own, and
// restored by build/ui-package-smoke/host, a host that composes the console beside an endpoint of
// its own and checks the page, the publisher wire and the Event Model round trip from the outside.
// That host is copied out of the repository first, under stop files, so nothing here reaches it.
//
// It also reads the package's nuspec, because "restores" does not say "restores only what a host
// should take": the dependency ids are pinned below, and a tool-only or test package joining them
// fails here rather than in somebody's lock file.
//
// Needs Node unless UiSmoke ran first in the same invocation (then the front end is already built
// and is reused, so both smokes check the same build).
partial class Build
{
    AbsolutePath UiPackageSmokeDirectory => RootDirectory / "artifacts" / "ui-package-smoke";

    AbsolutePath UiProject => RootDirectory / "src" / "Bobcat.Ui" / "Bobcat.Ui.csproj";

    // What a host composing the console takes with it. JasperFx and JasperFx.Events for the typed
    // Event Model descriptor; the three WolverineFx packages for the endpoints, the SignalR relay
    // and compiling them at run time. Nothing from a test framework, and not the TypeScript
    // contract generator's NJsonSchema (src/Bobcat.Ui.ContractGeneration keeps that).
    static readonly string[] UiPackageDependencies =
    [
        "JasperFx",
        "JasperFx.Events",
        "WolverineFx.Http",
        "WolverineFx.RuntimeCompilation",
        "WolverineFx.SignalR"
    ];

    Target UiPackageSmoke => _ => _
        .DependsOn(UiContracts)
        .After(UiSmoke)
        .Executes(() =>
        {
            UiPackageSmokeDirectory.CreateOrCleanDirectory();
            var packages = UiPackageSmokeDirectory / "packages";
            var host = UiPackageSmokeDirectory / "host";

            // A version nothing else uses, for the reason UiSmoke gives: a restore resolves through
            // the package cache by id and version.
            var version = $"0.0.0-uipackagesmoke.{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";

            var frontEndBuilt = SucceededTargets.Any(target => target.Name == nameof(UiSmoke));

            DotNetPack(s => s
                .SetProject(UiProject)
                .SetConfiguration(Configuration)
                .SetProperty("EmbedFrontend", "true")
                .SetProperty("SkipFrontendBuild", frontEndBuilt ? "true" : "false")
                .SetVersion(version)
                .SetOutputDirectory(packages));

            var package = packages / $"Bobcat.Ui.{version}.nupkg";
            AssertUiPackageContents(package);

            // The consumer, outside the repository's MSBuild: its own copy, stop files so no
            // Directory.Build.* or Directory.Packages.props above it applies, and a NuGet.config
            // whose only sources are the feed just packed and nuget.org. A developer's machine-wide
            // sources (a local feed of unreleased Wolverine builds, say) must not be what makes this
            // restore work.
            (RootDirectory / "build" / "ui-package-smoke" / "host").Copy(host);
            foreach (var stop in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
            {
                File.WriteAllText(host / stop, "<Project />\n");
            }

            // The smoke's package lands in a folder of its own rather than the machine's cache;
            // everything already restored is read from that cache as a fallback folder.
            var machineCache = Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } configured
                ? configured
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
            var smokeCache = UiPackageSmokeDirectory / "nuget";

            File.WriteAllText(host / "NuGet.config", new XDocument(
                new XElement("configuration",
                    new XElement("packageSources",
                        new XElement("clear"),
                        new XElement("add", new XAttribute("key", "bobcat-ui-package-smoke"), new XAttribute("value", packages.ToString())),
                        new XElement("add", new XAttribute("key", "nuget.org"), new XAttribute("value", "https://api.nuget.org/v3/index.json"))),
                    // A machine with package source mapping would otherwise refuse the smoke's feed:
                    // its sources and its mapping must be neither what makes this restore work nor
                    // what stops it.
                    new XElement("packageSourceMapping", new XElement("clear")),
                    new XElement("fallbackPackageFolders",
                        new XElement("clear"),
                        new XElement("add", new XAttribute("key", "machine"), new XAttribute("value", machineCache))))).ToString());

            var fixtures = new[]
            {
                RootDirectory / "src" / "Bobcat.Ui.Tests" / "Fixtures" / "crittercrush-supervised-bobcat-0.60.1.ndjson",
                RootDirectory / "build" / "ui-smoke" / "event-model.json"
            };

            DotNet(
                $"run --project {Quote(host / "BobcatUiPackageSmoke.csproj")} --configuration Release -p:BobcatUiVersion={version} -- {string.Join(" ", fixtures.Select(Quote)):nq}",
                host,
                environmentVariables: new Dictionary<string, string>(EnvironmentInfo.Variables)
                {
                    ["NUGET_PACKAGES"] = smokeCache,
                    // Nothing in the host publishes a run, but it must never look for a console either.
                    ["BOBCAT_MONITOR"] = "0"
                });
        });

    void AssertUiPackageContents(AbsolutePath package)
    {
        Assert.FileExists(package);

        using var zip = ZipFile.OpenRead(package);
        var entries = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);

        foreach (var expected in new[] { "lib/net10.0/Bobcat.Ui.dll", "lib/net10.0/Bobcat.Ui.xml", "LICENSE", "icon.png" })
        {
            Assert.True(entries.Contains(expected), $"{package.Name} has no {expected}");
        }

        using var nuspecStream = zip.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).Open();
        var nuspec = XDocument.Load(nuspecStream);
        XNamespace ns = nuspec.Root!.Name.Namespace;

        var dependencies = nuspec.Descendants(ns + "dependency")
            .Select(d => d.Attribute("id")!.Value)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        Assert.True(dependencies.SequenceEqual(UiPackageDependencies, StringComparer.Ordinal),
            $"{package.Name} depends on [{string.Join(", ", dependencies)}], expected [{string.Join(", ", UiPackageDependencies)}]. "
            + "A package a composing host should not restore belongs in a project of its own; a real new dependency belongs in UiPackageDependencies.");

        var frameworks = nuspec.Descendants(ns + "frameworkReference").Select(f => f.Attribute("name")!.Value).ToArray();
        Assert.True(frameworks.SequenceEqual(["Microsoft.AspNetCore.App"]),
            $"{package.Name} names the framework references [{string.Join(", ", frameworks)}], expected Microsoft.AspNetCore.App alone");

        Log.Information("{Package} depends on {Dependencies} and {Framework}", package.Name, string.Join(", ", dependencies), frameworks[0]);
    }
}
