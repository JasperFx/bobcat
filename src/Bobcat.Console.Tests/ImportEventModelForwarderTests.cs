using System.Text.Json;
using JasperFx.CommandLine;
using Shouldly;

namespace Bobcat.Console.Tests;

/// <summary>
/// bobcat#872: <c>import-event-model</c> moved to the critterstack CLI (JasperFx/critterstack#6). For one release it still
/// runs as it did, and then names the command that replaces it on standard error, so a <c>--json</c> consumer still reads
/// nothing but the JSON on standard output.
/// </summary>
public class ImportEventModelForwarderTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("bobcat-forwarder-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private static string board => Path.Combine(Tool.SourceDirectory, "Bobcat.EventModel.Tests", "Fixtures", "Import", "boards", "shop.yaml");

    private static ImportEventModelInput parse(params string[] args)
        => (ImportEventModelInput)new ImportEventModelCommand().Usages.BuildInput(new Queue<string>(args), new ActivatorCommandCreator());

    [Fact]
    public void the_forwarded_command_is_the_same_run_under_the_critterstack_verb()
    {
        var input = parse("board.yaml", "-m", "Shop", "--out", "src/Shop", "--chapter", "Ordering", "Billing",
            "--aggregate", "CancelOrder=Order", "--strong-typed-ids", "--json");

        ImportEventModelCommand.ForwardedCommand(input).ShouldBe(
            "critterstack import-event-model board.yaml --model Shop --out src/Shop --strong-typed-ids "
            + "--aggregate CancelOrder=Order --chapter Ordering Billing --json");
    }

    [Fact]
    public void a_path_with_a_space_is_quoted()
    {
        ImportEventModelCommand.ForwardedCommand(parse("my board.yaml")).ShouldBe("critterstack import-event-model 'my board.yaml'");
    }

    [Fact]
    public void the_notice_says_it_moved_and_how_to_install_the_replacement()
    {
        var notice = ImportEventModelCommand.MovedNotice(parse("board.yaml"));

        notice.ShouldContain("bobcat import-event-model has moved to the critterstack CLI");
        notice.ShouldContain("critterstack import-event-model board.yaml");
        notice.ShouldContain("dotnet tool install -g critterstack");
    }

    [Fact]
    public async Task it_still_imports_and_then_names_the_critterstack_command_on_standard_error()
    {
        var result = await Tool.Run("import-event-model", board, "--out", _directory, "--json");

        result.ExitCode.ShouldBe(0, result.Error);
        File.Exists(Path.Combine(_directory, "Features", "Ordering", "PlaceOrder.cs")).ShouldBeTrue();

        // --json keeps standard output to the JSON alone
        using var json = JsonDocument.Parse(result.Output);
        json.RootElement.GetProperty("model").GetString().ShouldBe("Shop");

        result.Error.ShouldContain("has moved to the critterstack CLI");
        result.Error.ShouldContain($"critterstack import-event-model {board} --out {_directory} --json");
    }

    [Fact]
    public async Task a_failed_import_still_fails_and_still_names_the_replacement()
    {
        var result = await Tool.Run("import-event-model", Path.Combine(_directory, "nope.yaml"));

        result.ExitCode.ShouldBe(1);
        result.Error.ShouldContain("No file at");
        result.Error.ShouldContain("critterstack import-event-model");
    }
}
