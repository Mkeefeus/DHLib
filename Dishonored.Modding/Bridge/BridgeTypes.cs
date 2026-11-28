namespace Dishonored.Modding.Bridge;

/// <summary>How a bridge command ended.</summary>
public enum BridgeStatus : byte
{
    /// <summary>The command succeeded.</summary>
    Ok = 0,

    /// <summary>The command failed. The output holds the reason.</summary>
    Failed = 1,

    /// <summary>The command did not run, because an earlier command in a stop-on-error batch failed.</summary>
    Skipped = 2,

    /// <summary>The game thread did not finish in time. The batch may have partly run.</summary>
    TimedOut = 3,
}

/// <summary>One command to run in the game.</summary>
/// <param name="Name">Command name, such as <c>property.get</c>.</param>
/// <param name="Arguments">Command arguments.</param>
public sealed record BridgeCommand(string Name, params string[] Arguments);

/// <summary>The result of one command.</summary>
/// <param name="Status">How the command ended.</param>
/// <param name="Output">The command's output, or the reason it failed.</param>
public sealed record BridgeResult(BridgeStatus Status, string Output)
{
    /// <summary>True if the command succeeded.</summary>
    public bool IsOk => Status == BridgeStatus.Ok;

    /// <summary>Returns the output, or throws <see cref="BridgeException"/> if the command did not succeed.</summary>
    public string RequireOk() => IsOk ? Output : throw new BridgeException($"{Status}: {Output}");
}

/// <summary>A script event observed in the game.</summary>
/// <param name="DroppedBefore">Events lost to a full queue just before this one.</param>
/// <param name="ClassName">Class of the object.</param>
/// <param name="ObjectPath">Full path of the object.</param>
/// <param name="FunctionName">The script function that ran, or the name of an event raised by the bridge.</param>
/// <param name="Detail">Extra data for events raised by the bridge. Empty for script events.</param>
public sealed record GameEvent(uint DroppedBefore, string ClassName, string ObjectPath, string FunctionName, string Detail);

/// <summary>What the bridge reported when connecting.</summary>
/// <param name="ProtocolVersion">Protocol version.</param>
/// <param name="GameBuild">Game build the bridge supports.</param>
/// <param name="Flavor"><c>release</c> or <c>debug</c>.</param>
/// <param name="HookActive">True if the bridge has hooked the game and can run game commands.</param>
public sealed record BridgeInfo(uint ProtocolVersion, string GameBuild, string Flavor, bool HookActive);

/// <summary>A bridge connection or command failed.</summary>
/// <param name="message">What went wrong.</param>
public class BridgeException(string message) : Exception(message);
