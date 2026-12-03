using System;
using System.IO;
using System.Xml.Linq;
using Nuke.Common;
using Nuke.Common.IO;
using Nuke.Common.Tooling;
using Nuke.Common.Tools.DotNet;
using static Nuke.Common.Tools.DotNet.DotNetTasks;

// What ui-smoke.yml runs, as `./build.sh UiSmoke` (bobcat#524).
//
// Packs the bobcat tool the way the Pack target does — EmbedFrontend=true, which runs npm ci and
// the Vite build inside the pack — installs that package into a tool path, and hands the installed
// executable to build/ui-smoke/smoke.sh, which starts `bobcat ui` and checks it from the outside:
// the embedded page and its assets, deep links, the publisher wire, the CLI queries, a second UI
// standing aside on the same port, and a Chromium pass over the run board and the canvas. The reasoning for each
// check lives in that script.
//
// Needs Node and python3 (for a free port); the browser leg downloads Chromium on first use.
// BOBCAT_UI_SMOKE_SKIP_BROWSER=1 skips that leg.
partial class Build
{
    AbsolutePath UiSmokeDirectory => RootDirectory / "artifacts" / "ui-smoke";

    // UiContracts first: the SPA's TypeScript contracts are generated, not committed (bobcat#604).
    Target UiSmoke => _ => _
        .DependsOn(UiContracts)
        .Executes(() =>
        {
            UiSmokeDirectory.CreateOrCleanDirectory();
            var packages = UiSmokeDirectory / "packages";
            var toolPath = UiSmokeDirectory / "tool";

            // A version nothing else uses: `dotnet tool install` resolves through the NuGet cache by
            // id and version, so re-installing the release version locally could hand back a
            // previously cached package instead of the one packed a second ago.
            var version = $"0.0.0-uismoke.{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";

            DotNetPack(s => s
                .SetProject(RootDirectory / "src" / "Bobcat.Console" / "Bobcat.Console.csproj")
                .SetConfiguration(Configuration)
                .SetProperty("EmbedFrontend", "true")
                .SetVersion(version)
                .SetOutputDirectory(packages));

            // A NuGet.config of the smoke's own rather than --add-source, which the SDK refuses outright on a
            // machine whose configuration uses package source mapping (bobcat#912). Its only sources are
            // the package just packed and nuget.org, and its mapping sends Bobcat.* to the first, so the
            // developer's own sources and mapping neither make this install work nor stop it.
            var config = UiSmokeDirectory / "NuGet.config";
            File.WriteAllText(config, new XDocument(
                new XElement("configuration",
                    new XElement("packageSources",
                        new XElement("clear"),
                        new XElement("add", new XAttribute("key", "bobcat-ui-smoke"), new XAttribute("value", packages.ToString())),
                        new XElement("add", new XAttribute("key", "nuget.org"), new XAttribute("value", "https://api.nuget.org/v3/index.json"))),
                    new XElement("packageSourceMapping",
                        new XElement("clear"),
                        new XElement("packageSource", new XAttribute("key", "bobcat-ui-smoke"),
                            new XElement("package", new XAttribute("pattern", "Bobcat.*"))),
                        new XElement("packageSource", new XAttribute("key", "nuget.org"),
                            new XElement("package", new XAttribute("pattern", "*")))))).ToString());

            DotNetToolInstall(s => s
                .SetPackageName("Bobcat.Console")
                .SetVersion(version)
                .SetToolInstallationPath(toolPath)
                .SetConfigFile(config));

            var bobcat = toolPath / (OperatingSystem.IsWindows() ? "bobcat.exe" : "bobcat");
            ProcessTasks
                .StartProcess("bash", $"\"{RootDirectory / "build" / "ui-smoke" / "smoke.sh"}\" \"{bobcat}\"", RootDirectory)
                .AssertZeroExitCode();
        });
}
