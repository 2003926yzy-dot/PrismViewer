using System;
using System.Collections;
using System.IO;
using UnityEngine;

public sealed partial class ViewerUI
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void StartAnimationSwitchProbe()
    {
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "-prismAnimationSwitchProbe") < 0) return;
        var ui = FindFirstObjectByType<ViewerUI>();
        if (ui != null) ui.StartCoroutine(ui.RunAnimationSwitchProbe());
    }

    IEnumerator RunAnimationSwitchProbe()
    {
        while (!_dbReady) yield return null;
        _selectedChar = "20";
        MagicaClothRuntimeActivator.CurrentCharacterId = "20";
        RefreshParts();
        while (IsCharacterLoadPending || CharacterLoader.Instance.IsSpringPhysicsRefreshPending) yield return null;

        const string dance = "107_kudara_dancelesson_02.anim";
        const string beach = "mot_014beachb_ucs_99_09_01.anim";
        const string noRoot = "121_forbip_dancelesson_01.anim";
        var entries = new[] {
            ("CSJJIWVZ7XYQEPAN3SM6B2SPHY", dance),
            ("BJKFL4ZDJ7DZDTBCO4RJBDZICM", beach),
            ("G372AZRSZULMZTJWZU73CWLZRE", noRoot)
        };
        var player = AnimationPlayer.Instance;
        var model = CharacterLoader.Instance.CurrentModel;
        var camera = Camera.main;
        if (model == null || !model.activeInHierarchy || player == null || camera == null)
        {
            Debug.LogError("[AnimSwitchProbe] Character or viewer camera unavailable");
            Application.Quit(1);
            yield break;
        }
        _rightTab = 4;
        var root = model.transform;
        var initial = root.localPosition;
        var initialRotation = root.localRotation;
        var output = Path.Combine(Application.temporaryCachePath, "animation_switch_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(output);
        Debug.Log($"[AnimSwitchProbe] output={output} baseline={initial:F3}");
        var passed = true;
        var step = 0;
        foreach (var index in new[] { 0, 0, 0, 1, 2, 0 })
        {
            var (bundle, clip) = entries[index];
            player.PlayAsync(bundle, clip, requireHumanoid: true);
            while (player.PreviewSelectionPending) yield return null;
            yield return new WaitForEndOfFrame();
            var actualName = player.CurrentClip?.name;
            var isExpected = player.IsPreviewActive && actualName != null &&
                Path.GetFileNameWithoutExtension(clip).Equals(actualName.Replace("_LUCS_", "_UCS_"), StringComparison.OrdinalIgnoreCase);
            var hasRoot = player.TryGetGameRootAnimationStartLocalTransform(model, out var start, out var rotation);
            var hips = model.GetComponent<Animator>()?.GetBoneTransform(HumanBodyBones.Hips);
            var screen = hips != null ? camera.WorldToViewportPoint(hips.position) : Vector3.zero;
            var inView = screen.z > 0 && screen.x > 0 && screen.x < .48f && screen.y > 0 && screen.y < 1;
            var stableStart = hasRoot
                ? (start - initial).sqrMagnitude < 1e-6f && Quaternion.Angle(rotation, initialRotation) < .05f
                // The optional preview stabilizer can move the actor <= 2 cm
                // during this sampled frame. Old staging offsets were metres.
                : (root.localPosition - initial).sqrMagnitude < .03f * .03f;
            var motionRetained = index == 2 || (root.localPosition - initial).sqrMagnitude > .25f;
            passed &= isExpected && hasRoot == (index != 2) && stableStart && inView && motionRetained;
            Debug.Log($"[AnimSwitchProbe] step={++step} clip={actualName} root={hasRoot} start={start:F3} world={root.position:F3} " +
                $"viewport={screen:F3} stableStart={stableStart} inView={inView} motionRetained={motionRetained}");
            ScreenCapture.CaptureScreenshot(Path.Combine(output, $"{step:00}.png"));
            yield return null;
        }

        // Submit several requests before the next frame: the last one owns playback.
        foreach (var index in new[] { 1, 0, 1, 0, 2 })
            player.PlayAsync(entries[index].Item1, entries[index].Item2, requireHumanoid: true);
        while (player.PreviewSelectionPending) yield return null;
        var latestWon = string.Equals(player.CurrentClip?.name, "121_ForbiP_Dancelesson_01", StringComparison.OrdinalIgnoreCase);
        player.PlayAsync(entries[0].Item1, entries[0].Item2, requireHumanoid: true);
        player.Stop();
        yield return null;
        yield return null;
        var stopStayed = !player.IsPreviewActive && !player.PreviewSelectionPending &&
                         (root.localPosition - initial).sqrMagnitude < 1e-6f;
        passed &= latestWon && stopStayed;
        Debug.Log($"[AnimSwitchProbe] {(passed ? "PASS" : "FAIL")} latestWon={latestWon} stopStayed={stopStayed}");
        Application.Quit(passed ? 0 : 1);
    }
}
