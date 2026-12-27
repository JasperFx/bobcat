using Spectre.Console;

namespace Bobcat.Rendering;

/// <summary>
/// Gives a console a width it can render into. With no terminal attached, .NET takes the console's
/// size from the terminfo entry <c>TERM</c> names, and some entries (<c>TERM=linux</c>) have none:
/// <see cref="Console.BufferWidth"/> is then -1, Spectre lays everything out in -1 columns, and
/// the output is empty with no error.
/// </summary>
internal static class ConsoleWidth
{
    /// <summary>Spectre's own fallback for a console whose width it cannot read.</summary>
    public const int Default = 80;

    /// <summary>Sets <see cref="Default"/> when <paramref name="console"/> reports no usable width.</summary>
    public static IAnsiConsole WithUsableWidth(this IAnsiConsole console)
    {
        if (console.Profile.Width <= 0) console.Profile.Width = Default;
        return console;
    }
}
