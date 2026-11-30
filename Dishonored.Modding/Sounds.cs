using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>Loads sounds that the current level does not have, so they can be used anywhere.</summary>
/// <remarks>
/// A loaded sound is kept until the game quits, so loading it once per game session is enough. Loading it again is safe
/// and does not load its audio twice. Nothing is loaded until it is asked for, either here or by showing a popup with the
/// sound (<see cref="PickupDisplays.ShowPopupAsync"/>).
/// </remarks>
public sealed class Sounds
{
    private readonly BridgeClient _bridge;

    internal Sounds(BridgeClient bridge) => _bridge = bridge;

    /// <summary>Loads a sound from <see cref="GameSounds"/>.</summary>
    /// <param name="sound">The sound, such as <see cref="GameSounds.Rune"/>.</param>
    /// <exception cref="ArgumentException">
    /// The sound is not in <see cref="GameSounds"/>. Use <see cref="LoadAsync(string, string)"/> for other sounds.
    /// </exception>
    /// <exception cref="BridgeException">The sound could not be loaded, or the bridge is too old to load sounds.</exception>
    public Task LoadAsync(string sound)
    {
        if (!GameSounds.Banks.TryGetValue(sound, out string? bank))
            throw new ArgumentException($"the bank of {sound} is not known, so it has to be given", nameof(sound));
        return LoadAsync(sound, bank);
    }

    /// <summary>Loads any sound event from its bank.</summary>
    /// <param name="sound">The event's path, such as "Snd_UI_Ingame.Snd_UI_Rune_Pickup". Its package must be in memory.</param>
    /// <param name="bank">
    /// The path of the bank that holds the event's audio, such as "Snd_UI_Ingame.Bank_UI_Ingame_Rune". Its package must be
    /// in memory. If the bank is not loaded, the game's files must have a .pck file with the bank's name.
    /// </param>
    /// <exception cref="BridgeException">The sound could not be loaded, or the bridge is too old to load sounds.</exception>
    public async Task LoadAsync(string sound, string bank) =>
        (await _bridge.RunAsync("sound.load", bank, sound)).RequireOk();
}
