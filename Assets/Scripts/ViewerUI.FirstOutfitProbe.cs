using System;
using System.Collections;
using System.IO;
using UnityEngine;

public sealed partial class ViewerUI
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void StartFirstOutfitProbe()
    {
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "-prismFirstOutfitProbe") < 0) return;
        var ui = FindFirstObjectByType<ViewerUI>();
        if (ui != null) ui.StartCoroutine(ui.RunFirstOutfitProbe());
    }

    IEnumerator RunFirstOutfitProbe()
    {
        using var batch = new PrismCoroutineBatch(new[] { VerifyFirstOutfits() }, concurrency: 1);
        yield return batch.Run();
        if (batch.Error != null)
        {
            Debug.LogError("[FirstOutfitProbe] FAIL " + batch.Error);
            Application.Quit(1);
        }
        else
        {
            Debug.Log("[FirstOutfitProbe] PASS firstEntry=True exactParts=True rejectIncomplete=True manualCard=True");
            Application.Quit(0);
        }
    }

    IEnumerator VerifyFirstOutfits()
    {
        var deadline = Time.realtimeSinceStartupAsDouble + 35;
        while (!_dbReady)
        {
            if (Time.realtimeSinceStartupAsDouble > deadline) throw new TimeoutException("Character index");
            yield return null;
        }
        var folder = Path.Combine(Application.temporaryCachePath, "first_outfit_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(folder);
        Debug.Log("[FirstOutfitProbe] output=" + folder);
        var loader = CharacterLoader.Instance;
        foreach (var id in new[] { "14", "24", "18", "23", "25", "26" })
        {
            QueueCharacterSelection(id);
            while (_selectedChar != id || IsCharacterLoadPending || loader.IsSpringPhysicsRefreshPending)
            {
                if (Time.realtimeSinceStartupAsDouble > deadline) throw new TimeoutException("Character " + id);
                yield return null;
            }
            AssertExactFirstOutfit(id);
            if (id == "14")
            {
                if (_equippedCostumeSet.set.setId != "414008")
                    throw new InvalidOperationException("Complete Amana 2241 should remain first.");
                var orbit = Camera.main.GetComponent<OrbitCamera>();
                if (orbit.distance < 3f || orbit.distance > 6.5f)
                    throw new InvalidOperationException($"Amana 2241 camera distance is out of range: {orbit.distance:F2}");
                Debug.Log($"[FirstOutfitProbe] Amana 2241 framing camDist={orbit.distance:F2}");
            }
            if (id == "18" && _equippedCostumeSet.set.setId != "418008")
                throw new InvalidOperationException("Complete Fuyuko 2164 should remain first.");
            if (id == "24" && _equippedCostumeSet.set.setId != "224015")
            {
                var before = _equippedCostumeSet;
                var hair = loader.CurrentHair;
                if (!_incompleteCostumes.TryGetValue("224015", out var reason) || !reason.Contains("coat_BS_b"))
                    throw new InvalidOperationException("The reported incomplete outfit was not identified.");
                SelectCostumeSetIndex(FindExactPartIndex(_bodies, "m_dress_2002_24sw02_00.prefab"));
                while (IsCharacterLoadPending || loader.IsSpringPhysicsRefreshPending)
                {
                    if (Time.realtimeSinceStartupAsDouble > deadline) throw new TimeoutException("Reject 224015");
                    yield return null;
                }
                if (_equippedCostumeSet != before || loader.CurrentHair != hair)
                    throw new InvalidOperationException("Incomplete manual outfit replaced the current set.");
                Debug.Log("[FirstOutfitProbe] rejected 224015 without assembly changes: " + reason);
            }
            if (id == "18")
            {
                SelectCostumeSetIndex(FindExactPartIndex(_bodies, "m_dress_2219_18imcf_00.prefab"));
                while (IsCharacterLoadPending || loader.IsSpringPhysicsRefreshPending)
                {
                    if (Time.realtimeSinceStartupAsDouble > deadline) throw new TimeoutException("Manual 318010");
                    yield return null;
                }
                AssertExactFirstOutfit(id);
                if (_equippedCostumeSet.set.setId != "318010")
                    throw new InvalidOperationException("Manual card did not equip 318010.");
            }
            ScreenCapture.CaptureScreenshot(Path.Combine(folder, id + ".png"));
            yield return null;
        }
    }

    void AssertExactFirstOutfit(string id)
    {
        var plan = _equippedCostumeSet;
        if (plan == null || plan.set.characterId != id || !IsCostumeSetEquipped(plan.set) ||
            CharacterLoader.Instance.CurrentCharacterId != id)
            throw new InvalidOperationException("No verified automatic outfit: " + id);
        Debug.Log($"[FirstOutfitProbe] char={id} set={plan.set.setId} body={plan.set.bodyPrefab} " +
            $"hair={plan.set.parts[1].prefab} accessories={plan.accessories.Count}");
    }
}
