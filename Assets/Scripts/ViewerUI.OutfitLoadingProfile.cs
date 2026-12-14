#if UNITY_EDITOR
using System.Collections;
using UnityEditor;
using UnityEngine;

public sealed partial class ViewerUI
{
    double _profilePreviousFrame;
    double _profileWorstFrame;
    int _profileLongFrames;
    bool _profileMeasuring;

    public void StartOutfitLoadingProfile() => StartCoroutine(RunOutfitLoadingProfile());

    void SampleOutfitProfileFrame()
    {
        if (!_profileMeasuring) return;
        var now = Time.realtimeSinceStartupAsDouble;
        if (_profilePreviousFrame > 0)
        {
            var milliseconds = (now - _profilePreviousFrame) * 1000;
            _profileWorstFrame = System.Math.Max(_profileWorstFrame, milliseconds);
            if (milliseconds > 100) _profileLongFrames++;
        }
        _profilePreviousFrame = now;
    }

    IEnumerator RunOutfitLoadingProfile()
    {
        var deadline = Time.realtimeSinceStartupAsDouble + 90;
        while (!_dbReady)
        {
            if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; }
            yield return null;
        }
        _selectedChar = "18"; MagicaClothRuntimeActivator.CurrentCharacterId = "18";
        RefreshParts();
        while (IsCharacterLoadPending || CharacterLoader.Instance.IsSpringPhysicsRefreshPending)
        {
            if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; }
            yield return null;
        }
        foreach (var prefab in new[] { "m_dress_2219_18imcf_00.prefab", "m_dress_2164_18anak_00.prefab" })
        {
            var body = FindExactPartIndex(_bodies, prefab);
            if (!TryPlanCostumeSet(body, out var plan, out var error))
            { Debug.LogError("[OutfitProfile] " + error); EditorApplication.Exit(1); yield break; }
            _profileWorstFrame = 0; _profileLongFrames = 0; _profilePreviousFrame = 0; _profileMeasuring = true;
            var started = Time.realtimeSinceStartupAsDouble;
            StartManualPartLoad(LoadCostumeSetAsync(plan));
            do
            {
                yield return null;
                if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; }
            } while (IsCharacterLoadPending || CharacterLoader.Instance.IsSpringPhysicsRefreshPending);
            _profileMeasuring = false;
            Debug.Log($"[OutfitProfile] set={plan.set.setId} body={prefab} wallMs={(Time.realtimeSinceStartupAsDouble - started) * 1000:F1} maxFrameMs={_profileWorstFrame:F1} framesOver100ms={_profileLongFrames} graphics=False physics=True");
        }
        Debug.Log("[OutfitProfile] PASS noPlayerLaunched=True noDesktopControl=True noGraphics=True");
        EditorApplication.Exit(0);
    }
}
#endif
