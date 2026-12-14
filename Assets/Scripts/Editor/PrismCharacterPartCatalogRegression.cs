using System;
using System.Collections.Generic;
using UnityEngine;

public static class PrismCharacterPartCatalogRegression
{
    public static void Validate()
    {
        var host = new GameObject("__CharacterPartCatalogRegression");
        try
        {
            var db = host.AddComponent<CharacterDatabase>();
            var entries = new List<CharacterDatabase.BundleEntry>();
            foreach (var kind in new[] { "head", "hair", "dress", "acce" })
            {
                entries.Add(new CharacterDatabase.BundleEntry
                {
                    containers = new List<string> { "cutscene/m_" + kind + "_reference_cut.prefab" }
                });
                entries.Add(new CharacterDatabase.BundleEntry
                {
                    containers = new List<string> { "Assets/Models/M_" + kind.ToUpperInvariant() + "_01.prefab" }
                });
                // Referencing a model inside a timeline is not a model prefab.
                entries.Add(new CharacterDatabase.BundleEntry
                {
                    containers = new List<string> { "cutscene/s10_31901000_01_cut_01.prefab", "m_" + kind + "_01.fbx" }
                });
            }
            db.ByCharacter.Add("1", entries);
            // The deliberately part-named prefab is allowed; the ordinary
            // timeline containing an FBX reference must not be selected.
            foreach (var parts in new[] { db.GetHeads("1"), db.GetHairs("1"), db.GetDresses("1"), db.GetAccessories("1") })
                if (parts.Count != 2) throw new Exception("Part catalog accepted a referenced FBX/timeline instead of a part prefab.");
            db.LoadIndex();
            foreach (var id in new[] { "87", "88" })
                if (!db.GetHeads(id).Exists(e => e.containers.Contains("m_head_" + id + ".prefab")))
                    throw new Exception("Verified catalog head missing: " + id);
            if (CharacterDatabase.CharIdToName("85") != "Miki Hoshii" || CharacterDatabase.CharIdToName("87") != "Takane Shijo" ||
                CharacterDatabase.CharIdToName("88") != "Makoto Kikuchi" || CharacterDatabase.CharIdToName("89") != "Haruka Amami" ||
                CharacterDatabase.CharIdToName("90") != "Hazuki Nanakusa" || CharacterDatabase.CharIdToName("91") != "Producer")
                throw new Exception("Character labels no longer match the captured game master.");
            Debug.Log("[CharacterPartCatalogRegression] PASS prefabIdentity=True timelineReferenceExcluded=True");
        }
        finally { UnityEngine.Object.DestroyImmediate(host); }
    }
}
