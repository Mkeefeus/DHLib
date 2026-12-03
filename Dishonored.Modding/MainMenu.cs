using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>Locks the main menu's missions, turns its mission select on and off, and reports what the menu does.</summary>
/// <remarks>
/// <para>The main menu's Missions list starts a mission from the game's own mission start save (<c>DisMission0.sav</c> to
/// <c>DisMission8.sav</c>), with whatever the player held when that save was written. Three ways to stop that, which can be
/// used together:</para>
/// <list type="bullet">
/// <item><see cref="LockMissionListAsync"/> shows every mission in the Missions list locked, as the game shows a mission
/// not reached yet: a padlock on hover, and Enter or a click only plays the failure sound. The list builds its items again
/// on every open and tab switch, so lock it again after <see cref="MissionListShown"/>.</item>
/// <item><see cref="LockMissionsButtonAsync"/> greys the Missions button out the way the game draws a locked entry, and the
/// menu ignores clicks and Enter on it. The menu builds its buttons again every time the main screen opens, which undoes
/// the lock, so lock it again after <see cref="MainScreenShown"/>.</item>
/// <item><see cref="BlockMissionSelectAsync"/> makes the game skip the click on a mission inside the list, so no
/// confirmation box appears and nothing loads. It lasts until turned off.</item>
/// </list>
/// <para>All three were tried in game. Continue, Load Game and the rest of the menu work as usual.</para>
/// </remarks>
public sealed class MainMenu
{
    private const string MenuScreen = "DisGFxMoviePlayerMainMenu";
    private const string SelectFunction = "OnMissionSelected";
    private const string RebuildFunction = "Req_CanContinueGame";  // the menu asks this just before it builds its buttons
    private const string Buttons = "_root.mainMenu_mc._menu_mc";
    private const string MissionsCamera = "MissionsScreen";
    private const string MissionList = "_root.missions_mc._slide_mc";
    private const string MissionItem = "_items_mc.item";
    private static readonly string[] ListShownFunctions = ["OnCampaignTabSelected", "OnDLCTabSelected"];
    private const int MaxButtons = 12;
    private const int MaxListItems = 16;

    private readonly BridgeClient _bridge;
    private readonly GameEvents _events;
    private bool _listening;
    private bool _watchingRebuilds;
    private string? _movie;

    internal MainMenu(BridgeClient bridge, GameEvents events)
    {
        _bridge = bridge;
        _events = events;
    }

    /// <summary>True if this client turned mission select off and has not turned it back on.</summary>
    public bool IsMissionSelectBlocked { get; private set; }

    /// <summary>
    /// Raised when the player clicks a mission in the main menu's Missions list while mission select is off. The game does
    /// not say which mission. Handlers must be quick.
    /// </summary>
    public event Action? MissionSelectBlocked;

    /// <summary>
    /// Raised just before the main menu builds its buttons: when it first opens and each time the player comes back to the
    /// main screen from a submenu. The new buttons exist a moment later. Only after <see cref="StartAsync"/>. Handlers
    /// must be quick.
    /// </summary>
    public event Action? MainScreenShown;

    /// <summary>
    /// Raised when the Missions list fills a tab (campaign or DLC): when the list opens and when the player switches tabs.
    /// The items exist a moment later. Only after <see cref="StartAsync"/>. Handlers must be quick.
    /// </summary>
    public event Action? MissionListShown;

    /// <summary>
    /// Starts raising <see cref="MainScreenShown"/> and <see cref="MissionListShown"/>. Safe to call more than once. The
    /// watches survive loads.
    /// </summary>
    public async Task StartAsync()
    {
        await ListenAsync();
        await WatchScreensAsync();
        _watchingRebuilds = true;
    }

    /// <summary>
    /// Locks every mission in the Missions list as the game shows a locked mission: the locked look, a padlock on hover,
    /// and Enter or a click only plays the failure sound. Returns how many were locked, or -1 if the list is not showing.
    /// </summary>
    /// <remarks>
    /// The lock lasts until the list builds its items again (opening it again, or switching tabs); see
    /// <see cref="MissionListShown"/>. The selection strokes are not dimmed as on a mission the game locks itself.
    /// </remarks>
    /// <exception cref="BridgeException">A step failed after the list was found.</exception>
    public async Task<int> LockMissionListAsync()
    {
        string? movie = await FindMovieAsync();
        if (movie is null) return -1;

        // Three batches, each run in one game frame, so the list shows unlocked for as short a time as possible.
        var reads = new List<BridgeCommand> { Call(movie, "GetVariableString", $"{MissionList}._menuContent.length") };
        for (int i = 0; i < MaxListItems; i++) reads.Add(Call(movie, "GetVariableString", $"{MissionList}.{MissionItem}{i}._name"));
        var read = await _bridge.RunBatchAsync(reads);
        if (!read[0].IsOk || !int.TryParse(ReturnValue(read[0].Output), out int items) || items <= 0) return -1;
        int built = 0;
        while (built < Math.Min(items, MaxListItems) && read[built + 1].IsOk && ReturnValue(read[built + 1].Output) == $"item{built}") built++;
        if (built == 0) return -1;

        var setAndFind = new List<BridgeCommand>();
        for (int i = 0; i < built; i++)
        {
            string item = $"{MissionList}.{MissionItem}{i}";
            setAndFind.Add(Call(movie, "SetVariableBool", $"{MissionList}._menuContent.{i}.lockState", "1"));
            setAndFind.Add(Call(movie, "GetVariableObject", item));
            setAndFind.Add(Call(movie, "GetVariableObject", $"{item}._nameBkgd_mc"));
        }
        var found = await _bridge.RunBatchAsync(setAndFind);
        foreach (var result in found) result.RequireOk();

        var frames = found.Where((_, index) => index % 3 != 0)
            .Select(result => ReturnValue(result.Output))
            .Where(handle => handle is not ("" or "None"))
            .Select(handle => new BridgeCommand("function.call", handle, "GotoAndStop", "stop_lock"))
            .ToList();
        foreach (var result in await _bridge.RunBatchAsync(frames)) result.RequireOk();
        return built;
    }

    private static BridgeCommand Call(string movie, string function, params string[] arguments) =>
        new("function.call", [movie, function, .. arguments]);

    /// <summary>
    /// Locks the Missions button on the main screen, as the game shows a locked entry: greyed out, and clicks and Enter do
    /// nothing. Returns false if the main screen's buttons are not showing (no main menu, or a submenu is open).
    /// </summary>
    /// <remarks>The lock lasts until the menu builds its buttons again; see <see cref="MainScreenShown"/>.</remarks>
    /// <exception cref="BridgeException">A step failed after the button was found.</exception>
    public async Task<bool> LockMissionsButtonAsync()
    {
        string? movie = await FindMovieAsync();
        if (movie is null) return false;

        var reads = new List<BridgeCommand>();
        for (int i = 0; i < MaxButtons; i++)
            reads.Add(new BridgeCommand("function.call", movie, "GetVariableString", $"{Buttons}._menuContent.{i}.cameraID"));
        var cameras = await _bridge.RunBatchAsync(reads);
        int index = -1;
        for (int i = 0; i < cameras.Count && index < 0; i++)
            if (cameras[i].IsOk && ReturnValue(cameras[i].Output) == MissionsCamera) index = i;
        if (index < 0)
        {
            _movie = null;  // the menu may have closed; find it again next time
            return false;
        }

        string button = $"{Buttons}._btnContainer_mc.btn{index}";
        var exists = await _bridge.RunAsync("function.call", movie, "GetVariableString", $"{button}._name");
        if (!exists.IsOk || ReturnValue(exists.Output) != $"btn{index}") return false;

        (await _bridge.RunAsync("function.call", movie, "SetVariableBool", $"{Buttons}._menuContent.{index}.lockState", "1")).RequireOk();
        string handle = ReturnValue((await _bridge.RunAsync("function.call", movie, "GetVariableObject", button)).RequireOk());
        if (handle is "" or "None") return false;
        (await _bridge.RunAsync("function.call", handle, "GotoAndStop", "stop_lock")).RequireOk();
        return true;
    }

    /// <summary>
    /// Turns the main menu's mission select off: clicking a mission in the Missions list does nothing. Safe to call more than
    /// once. Raises <see cref="MissionSelectBlocked"/> on each click.
    /// </summary>
    /// <remarks>
    /// The setting lives in the bridge, not in a save: it lasts through loads and level changes, and after this client
    /// disconnects, until <see cref="AllowMissionSelectAsync"/> runs or the bridge unloads.
    /// </remarks>
    /// <exception cref="BridgeException">The bridge refused the watch.</exception>
    public async Task BlockMissionSelectAsync()
    {
        if (IsMissionSelectBlocked) return;
        await ListenAsync();
        (await _bridge.RunAsync("events.watch", MenuScreen, SelectFunction, "block")).RequireOk();
        IsMissionSelectBlocked = true;
    }

    /// <summary>Turns the main menu's mission select back on. Safe to call when it is already on.</summary>
    /// <remarks>This removes every bridge watch on the main menu class, including any added through the raw bridge, then
    /// restores this class's own watches for <see cref="MainScreenShown"/> and <see cref="MissionListShown"/>.</remarks>
    /// <exception cref="BridgeException">The bridge refused the call.</exception>
    public async Task AllowMissionSelectAsync()
    {
        (await _bridge.RunAsync("events.unwatch", MenuScreen)).RequireOk();
        IsMissionSelectBlocked = false;
        if (_watchingRebuilds) await WatchScreensAsync();
    }

    private async Task WatchScreensAsync()
    {
        foreach (string function in ListShownFunctions.Prepend(RebuildFunction))
            (await _bridge.RunAsync("events.watch", MenuScreen, function)).RequireOk();
    }

    private async Task ListenAsync()
    {
        await _events.StartAsync();
        if (_listening) return;
        _events.ScriptEvent += OnScriptEvent;
        _listening = true;
    }

    private async Task<string?> FindMovieAsync()
    {
        if (_movie is not null) return _movie;
        var found = await _bridge.RunAsync("object.find", "*", MenuScreen, "8");
        if (!found.IsOk) return null;
        _movie = found.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith(MenuScreen + " ", StringComparison.Ordinal) && !line.Contains("Default__", StringComparison.Ordinal))
            .Select(line => line[(line.IndexOf(' ') + 1)..])
            .FirstOrDefault();
        return _movie;
    }

    // function.call prints "ReturnValue = <value>", with quotes around strings.
    private static string ReturnValue(string output)
    {
        const string Prefix = "ReturnValue = ";
        int start = output.IndexOf(Prefix, StringComparison.Ordinal);
        if (start < 0) return "";
        string value = output[(start + Prefix.Length)..].Split('\n')[0].Trim();
        return value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;
    }

    private void OnScriptEvent(GameEvent gameEvent)
    {
        if (gameEvent.ClassName != MenuScreen) return;
        if (gameEvent.FunctionName == SelectFunction && gameEvent.Detail == "blocked") MissionSelectBlocked?.Invoke();
        else if (gameEvent.FunctionName == RebuildFunction)
        {
            _movie = gameEvent.ObjectPath;
            MainScreenShown?.Invoke();
        }
        else if (ListShownFunctions.Contains(gameEvent.FunctionName))
        {
            _movie = gameEvent.ObjectPath;
            MissionListShown?.Invoke();
        }
    }
}
