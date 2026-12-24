using System.Reflection;

namespace WSLCC.Core;

/// <summary>The version of the program that runs, and not of this library: only the app project sets one.</summary>
public static class AppVersion
{
    private const int ShortCommitLength = 7;

    private static readonly Assembly Program = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();

    /// <summary>For example 1.11.0.</summary>
    public static string Number { get; } = Program.GetName().Version is { } version
        ? $"{version.Major}.{version.Minor}.{version.Build}"
        : "0.0.0";

    /// <summary>The start of the commit it was built from, or an empty text when the build did not write one.</summary>
    public static string Commit { get; } = ReadCommit();

    private static string ReadCommit()
    {
        // The .NET SDK writes "1.11.0+<commit>".
        var text = Program.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty;
        var plus = text.IndexOf('+');
        return plus < 0 ? string.Empty : text[(plus + 1)..][..Math.Min(ShortCommitLength, text.Length - plus - 1)];
    }
}
