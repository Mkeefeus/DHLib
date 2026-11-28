using System.Globalization;
using System.Text.RegularExpressions;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>Reads engine arrays in full. The bridge's formatted array text stops at 200 elements.</summary>
internal static partial class BridgeArrays
{
    public const int BatchSize = 256;

    /// <summary>Returns the formatted text of every element of an array property.</summary>
    public static async Task<IReadOnlyList<string>> ReadElementsAsync(BridgeClient bridge, string objectPath, string arrayProperty)
    {
        string summary = (await bridge.RunAsync("property.get", objectPath, arrayProperty)).RequireOk();
        Match countMatch = CountPattern().Match(summary);
        if (!countMatch.Success)
            throw new BridgeException($"{arrayProperty} is not an array: {summary[..Math.Min(60, summary.Length)]}");
        int count = int.Parse(countMatch.Groups[1].Value, CultureInfo.InvariantCulture);

        var elements = new List<string>(count);
        for (int start = 0; start < count; start += BatchSize)
        {
            int end = Math.Min(start + BatchSize, count);
            var commands = Enumerable.Range(start, end - start)
                .Select(i => new BridgeCommand("property.get", objectPath, $"{arrayProperty}[{i}]"))
                .ToList();
            foreach (var result in await bridge.RunBatchAsync(commands, stopOnError: true)) elements.Add(result.RequireOk());
        }
        return elements;
    }

    [GeneratedRegex(@"^\[(\d+)\]")]
    private static partial Regex CountPattern();
}
