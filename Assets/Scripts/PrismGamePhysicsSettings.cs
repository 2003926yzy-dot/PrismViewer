using MagicaCloth2;
using UnityEngine;

public static class PrismGamePhysicsSettings
{
    // Captured from C:\DMMGAMES\SONGforPRISM, 2026-11-20.
    // Do not retune authored per-cloth forces when correcting the clock/phase.
    public const int Frequency = 120;
    public const int MaxStepsPerFrame = 2;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Apply()
    {
        MagicaManager.SetSimulationFrequency(Frequency);
        MagicaManager.SetMaxSimulationCountPerFrame(MaxStepsPerFrame);
        MagicaManager.SetUpdateLocation(TimeManager.UpdateLocation.LastAfterLateUpdate);
        Debug.Log($"[GamePhysicsSettings] frequency={MagicaManager.GetSimulationFrequency()} maxSteps={MagicaManager.GetMaxSimulationCountPerFrame()} phase={MagicaManager.GetUpdateLocation()}");
    }
}
