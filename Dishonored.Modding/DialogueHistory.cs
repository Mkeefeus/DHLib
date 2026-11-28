using System.Text.RegularExpressions;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>
/// The player keeps a history of play-once conversations. On a replay, an entry left in it makes scenes skip or wait
/// forever, which shows up as black screens and soft-locks.
/// </summary>
/// <remarks>
/// Entries are hidden by renaming them, because the game ignores a zeroed play count. Each replay adds about one new entry.
/// </remarks>
public sealed partial class DialogueHistory
{
    private const string HiddenSuffix = "_replay";
    private static readonly string[] HistoryProperties = ["m_DialogSaveData", "m_DialogSaveData_Global"];

    private readonly BridgeClient _bridge;

    internal DialogueHistory(BridgeClient bridge) => _bridge = bridge;

    /// <summary>Hides every played conversation of a mission so its scenes play again.</summary>
    /// <param name="mission">The mission.</param>
    /// <returns>How many conversations were hidden.</returns>
    public Task<int> HideForMissionAsync(Mission mission) => HideAsync(MissionDefinition.For(mission).DialoguePackages);

    /// <summary>Hides played conversations in dialogue trees whose package starts with one of the prefixes.</summary>
    /// <param name="packagePrefixes">Package prefixes, such as <c>L_Pub_FromBrothel</c>.</param>
    /// <returns>How many conversations were hidden.</returns>
    public Task<int> HideAsync(params string[] packagePrefixes) =>
        RenameAsync(packagePrefixes, name => name.EndsWith(HiddenSuffix, StringComparison.Ordinal) ? null : name + HiddenSuffix);

    /// <summary>Marks hidden conversations as played again.</summary>
    /// <param name="packagePrefixes">Package prefixes, such as <c>L_Pub_FromBrothel</c>.</param>
    /// <returns>How many conversations were restored.</returns>
    public Task<int> RestoreAsync(params string[] packagePrefixes) =>
        RenameAsync(packagePrefixes, name => name.EndsWith(HiddenSuffix, StringComparison.Ordinal) ? name[..^HiddenSuffix.Length] : null);

    /// <summary>Checks whether a conversation is in the history, hidden or not.</summary>
    /// <param name="packagePrefix">Package prefix of the dialogue tree.</param>
    /// <param name="nameFragment">Part of the conversation's name.</param>
    public async Task<bool> ContainsAsync(string packagePrefix, string nameFragment)
    {
        foreach (string history in HistoryProperties)
        {
            var trees = await BridgeArrays.ReadElementsAsync(_bridge, GamePaths.PlayerPawn, $"{history}.m_DialogData");
            foreach (string tree in trees)
            {
                Match treeName = TreePattern().Match(tree);
                if (!treeName.Success || !treeName.Groups[1].Value.StartsWith(packagePrefix, StringComparison.Ordinal)) continue;
                if (ConversationPattern().Matches(tree).Any(entry => entry.Groups[1].Value.Contains(nameFragment, StringComparison.Ordinal)))
                    return true;
            }
        }
        return false;
    }

    // newName returns the replacement, or null to leave an entry alone.
    private async Task<int> RenameAsync(string[] packagePrefixes, Func<string, string?> newName)
    {
        var renames = new List<BridgeCommand>();
        foreach (string history in HistoryProperties)
        {
            string arrayPath = $"{history}.m_DialogData";
            var trees = await BridgeArrays.ReadElementsAsync(_bridge, GamePaths.PlayerPawn, arrayPath);
            for (int tree = 0; tree < trees.Count; tree++)
            {
                Match treeName = TreePattern().Match(trees[tree]);
                if (!treeName.Success || !packagePrefixes.Any(p => treeName.Groups[1].Value.StartsWith(p, StringComparison.Ordinal))) continue;

                int conversation = 0;
                foreach (Match entry in ConversationPattern().Matches(trees[tree]))
                {
                    if (newName(entry.Groups[1].Value) is { } replacement)
                        renames.Add(new BridgeCommand("property.set", GamePaths.PlayerPawn,
                            $"{arrayPath}[{tree}].m_ConvData[{conversation}].m_Conversation", replacement));
                    conversation++;
                }
            }
        }

        foreach (var chunk in renames.Chunk(BridgeArrays.BatchSize))
            foreach (var result in await _bridge.RunBatchAsync(chunk, stopOnError: true)) result.RequireOk();
        return renames.Count;
    }

    [GeneratedRegex("m_DialogTree=\"([^\"]*)\"")]
    private static partial Regex TreePattern();

    [GeneratedRegex("m_Conversation=\"([^\"]*)\"")]
    private static partial Regex ConversationPattern();
}
