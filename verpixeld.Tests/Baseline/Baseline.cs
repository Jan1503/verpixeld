using System.Runtime.CompilerServices;

namespace verpixeld.Tests.Baseline;

/// <summary>
///     Lists that other programs depend on (routes, Home Assistant ids), kept as text files next to this one.
///     A test that fails here shows what would break outside. When the change is wanted, run the tests once
///     with VERPIXELD_UPDATE_BASELINE=1 and review the diff of the file.
/// </summary>
internal static class BaselineFile
{
    public static void Check(string name, IEnumerable<string> actual, [CallerFilePath] string here = "")
    {
        var path = Path.Combine(Path.GetDirectoryName(here)!, name);
        var lines = actual.ToList();
        if (Environment.GetEnvironmentVariable("VERPIXELD_UPDATE_BASELINE") == "1")
            File.WriteAllText(path, string.Join('\n', lines) + "\n");
        var expected = File.ReadAllLines(path).Where(l => l.Length > 0).ToList();
        Assert.Equal((IEnumerable<string>)[], expected.Except(lines).Select(l => "missing: " + l)
            .Concat(lines.Except(expected).Select(l => "new: " + l)));
    }
}
