namespace Bobcat.Runtime;

/// <summary>
/// bobcat#931. The Bobcat error reference: one public docs page per exception, which explains the problem and the fix,
/// and ends by naming the AI skill that covers it. An exception links to its page through
/// <see cref="Exception.HelpLink"/>, and, where its message is Bobcat's own words rather than a specification's
/// failure text, through the last line of its message too: <c>See https://bobcat.jasperfx.net/errors/&lt;page&gt;</c>.
/// </summary>
/// <remarks>
/// <para>
/// The Critter Stack convention of JasperFx's <c>ExceptionHelpLink</c> (jasperfx#1341), written here because the
/// core package takes no JasperFx dependency (#744). The line is the same, so a log line reads the same whichever
/// library threw.
/// </para>
/// <para>
/// The pattern for an exception type: set <see cref="Exception.HelpLink"/> in its constructor, and override
/// <see cref="Exception.Message"/> through <see cref="AppendTo"/>.
/// <code>
/// public class BobcatConfigurationException : Exception
/// {
///     public BobcatConfigurationException(string message) : base(message)
///     {
///         HelpLink = BobcatErrorReference.For("bobcat-configuration-exception");
///     }
///
///     public override string Message => BobcatErrorReference.AppendTo(base.Message, HelpLink);
/// }
/// </code>
/// </para>
/// </remarks>
public static class BobcatErrorReference
{
    /// <summary>
    /// Root of the Bobcat error reference. Each page is the exception type's name in kebab case, such as
    /// <c>bobcat-configuration-exception</c>.
    /// </summary>
    public const string Root = "https://bobcat.jasperfx.net/errors/";

    /// <summary>The address of one page of the error reference.</summary>
    public static string For(string page) => Root + page;

    /// <summary>The line appended to an exception's message: <c>See {helpLink}</c>.</summary>
    public static string SeeLine(string helpLink) => "See " + helpLink;

    /// <summary>
    /// <paramref name="message"/> with <see cref="SeeLine"/> appended as its last line. Returns the message unchanged
    /// when <paramref name="helpLink"/> is null or empty, or when the message already ends with that line.
    /// </summary>
    public static string AppendTo(string? message, string? helpLink)
    {
        message ??= string.Empty;
        if (string.IsNullOrEmpty(helpLink)) return message;

        var line = SeeLine(helpLink);
        if (message.EndsWith(line, StringComparison.Ordinal)) return message;

        return message.Length == 0 ? line : message.TrimEnd() + Environment.NewLine + line;
    }
}
