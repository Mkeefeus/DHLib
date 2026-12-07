namespace Dishonored.Modding;

/// <summary>Easing curves copied from the game's own Flash UI (<c>mx.transitions.easing</c>). Each maps progress 0 to 1 onto 0 to 1.</summary>
public static class Easing
{
    /// <summary>Quintic ease-out: fast start, long gentle stop. The game's <c>Strong.easeOut</c>.</summary>
    /// <param name="t">Progress from 0 to 1.</param>
    public static float StrongOut(float t)
    {
        float u = t - 1;
        return u * u * u * u * u + 1;
    }

    /// <summary>Ease-out that overshoots a little before settling. The game's <c>Back.easeOut</c>.</summary>
    /// <param name="t">Progress from 0 to 1.</param>
    public static float BackOut(float t)
    {
        const float Overshoot = 1.70158f;
        float u = t - 1;
        return u * u * ((Overshoot + 1) * u + Overshoot) + 1;
    }
}

/// <summary>
/// A value easing toward a target. A new target starts from wherever the value is now, like the game's <c>tweenTo</c>.
/// Time is passed in, so it can be driven by a clock or by test timestamps. Not thread-safe.
/// </summary>
public sealed class Tween
{
    private float _from, _to;
    private float _seconds = 1;
    private DateTime _started = DateTime.MinValue;
    private Func<float, float> _ease = Easing.StrongOut;

    /// <summary>Jumps to a value with no animation.</summary>
    /// <param name="value">The value.</param>
    public void Set(float value)
    {
        _from = _to = value;
        _started = DateTime.MinValue;
    }

    /// <summary>Starts moving from the current value to a target.</summary>
    /// <param name="target">Where to end up.</param>
    /// <param name="seconds">How long the move takes.</param>
    /// <param name="ease">The curve, such as <see cref="Easing.StrongOut"/>.</param>
    /// <param name="now">The current time.</param>
    public void Start(float target, float seconds, Func<float, float> ease, DateTime now)
    {
        _from = Value(now);
        _to = target;
        _seconds = seconds;
        _ease = ease;
        _started = now;
    }

    /// <summary>True until the move has finished.</summary>
    /// <param name="now">The current time.</param>
    public bool IsRunning(DateTime now) => (now - _started).TotalSeconds < _seconds;

    /// <summary>The value at a time.</summary>
    /// <param name="now">The current time.</param>
    public float Value(DateTime now)
    {
        float t = (float)((now - _started).TotalSeconds / _seconds);
        return t >= 1 ? _to : _from + (_to - _from) * _ease(MathF.Max(0, t));
    }
}
