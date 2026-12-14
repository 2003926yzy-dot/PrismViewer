// Animation time is elapsed time, not a simulation stability timestep.
// Physics owns its own substeps; neither a minimum nor a maximum frame delta
// belongs here. A floor speeds up high-FPS playback, a ceiling slows hitches.
public sealed class PrismAnimationClock
{
    double previous;
    bool initialized;

    public void Reset(double timestamp)
    {
        initialized = !double.IsNaN(timestamp) && !double.IsInfinity(timestamp) && timestamp >= 0;
        previous = initialized ? timestamp : 0;
    }

    public float Step(double timestamp, bool fixedCapture, float fixedStep)
    {
        float elapsed = 0;
        if (!double.IsNaN(timestamp) && !double.IsInfinity(timestamp) && timestamp >= 0)
        {
            if (initialized && timestamp >= previous) elapsed = (float)(timestamp - previous);
            previous = timestamp;
            initialized = true;
        }
        return Delta(elapsed, fixedCapture, fixedStep);
    }

    public static float Delta(float unscaledElapsed, bool fixedCapture, float fixedStep)
    {
        var elapsed = fixedCapture && fixedStep > 0f ? fixedStep : unscaledElapsed;
        return elapsed >= 0f && !float.IsInfinity(elapsed) && !float.IsNaN(elapsed) ? elapsed : 0f;
    }
}
