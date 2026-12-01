using System.CommandLine;
using System.CommandLine.Help;
using System.Text;

namespace SSLense.Cli;

/// <summary>
/// Writes docs/cli.md, the command reference, from the CLI's own commands, so it cannot drift from them
/// (docs/design/docs-site.md). A hidden command runs it; a test compares the result with the committed file.
/// </summary>
internal static class CliReference
{
    public const string CommandName = "write-cli-reference";

    public static Command Create(RootCommand root)
    {
        var fileOption = new Option<string>("--file") { Required = true, Description = "Where to write the reference." };
        var command = new Command(CommandName, "Write the command reference, docs/cli.md.") { Hidden = true };
        command.Options.Add(fileOption);
        command.SetAction(parseResult =>
        {
            File.WriteAllText(parseResult.GetRequiredValue(fileOption), Render(root), new UTF8Encoding(false));
            return CliExitCodes.Success;
        });
        return command;
    }

    public static string Render(RootCommand root)
    {
        var text = new StringBuilder();
        text.Append("# SSLense command line reference\n\n");
        text.Append(Escape(root.Description)).Append("\n\n");
        text.Append("Run `SSLense.Cli` in an elevated terminal: every command except `--help` needs Administrator rights. ");
        text.Append("Add `--help` to any command to see this in the terminal, and `--json` to any command for one JSON document instead of text (see the automation guide).\n\n");
        text.Append("This page is generated from the command line itself (`src/SSLense.Cli/CliReference.cs`); do not edit it by hand.\n");
        foreach (var command in Visible(root.Subcommands))
        {
            Write(text, command, "SSLense.Cli", 2);
        }

        return text.ToString();
    }

    private static void Write(StringBuilder text, Command command, string parent, int level)
    {
        var path = $"{parent} {command.Name}";
        text.Append('\n').Append(new string('#', Math.Min(level, 4))).Append(' ').Append(path).Append("\n\n");
        if (!string.IsNullOrWhiteSpace(command.Description))
        {
            text.Append(Escape(command.Description)).Append("\n\n");
        }

        var arguments = command.Arguments.Where(argument => !argument.Hidden).ToArray();
        var options = command.Options.Where(option => !option.Hidden && !option.Recursive && option is not HelpOption and not VersionOption).ToArray();
        if (arguments.Length > 0 || options.Length > 0)
        {
            text.Append("| Option | Description |\n|---|---|\n");
            foreach (var argument in arguments)
            {
                text.Append("| `<").Append(argument.HelpName ?? argument.Name).Append(">` | ").Append(Cell(argument.Description)).Append(" |\n");
            }

            foreach (var option in options)
            {
                var names = string.Join(", ", new[] { option.Name }.Concat(option.Aliases.Order(StringComparer.Ordinal)).Select(name => $"`{name}`"));
                var description = Cell(option.Description);
                text.Append("| ").Append(names).Append(" | ").Append(option.Required ? $"**Required.** {description}" : description).Append(" |\n");
            }
        }

        foreach (var subcommand in Visible(command.Subcommands))
        {
            Write(text, subcommand, path, level + 1);
        }
    }

    private static IEnumerable<Command> Visible(IEnumerable<Command> commands) => commands.Where(command => !command.Hidden);

    /// <summary>Plain text for Markdown: angle brackets would read as HTML.</summary>
    private static string Escape(string? value) =>
        (value ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    /// <summary>One table cell: no line breaks, and a pipe that does not end the cell.</summary>
    private static string Cell(string? value) =>
        Escape(value).Replace("\n", " ", StringComparison.Ordinal).Replace("|", "\\|", StringComparison.Ordinal);
}
