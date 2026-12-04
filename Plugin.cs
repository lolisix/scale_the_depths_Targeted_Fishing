using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using UnityEngine.UI;
using Il2CppDictionary = Il2CppSystem.Collections.Generic.Dictionary<string, FishSpeciesSaveData>;
using Il2CppStringList = Il2CppSystem.Collections.Generic.List<string>;

namespace FishFinderBait;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public class Plugin : BasePlugin
{
    public const string PluginGuid = "com.lecoo.scalethedepths.fishfinderbait";
    public const string PluginName = "Fish Finder Bait";
    public const string PluginVersion = "0.1.0";

    public const string BaitId = "BAIT-FishFinder-001";
    public const string BaitDisplayName = "鱼群探测器";
    public const string BaitDescription = "装备后，水下会显示一个箭头，指向附近尚未发现的鱼或尚未发现的颜色变种。";

    internal static ManualLogSource Logger = null!;

    // The effect instance attached to our custom bait. It is only a carrier; its
    // ApplyEffect/RemoveEffect are never called because BaitManager.ApplyBaitEffect
    // is intercepted for our bait id.
    internal static CompassBaitEffect CustomEffect;
    internal static float DetectionDistance = 100f;

    internal static HookLocatorArrowUI Arrow;
    internal static Transform CurrentTarget;
    internal static float NextScanTime;
    internal static Image ArrowImage;
    internal static RectTransform ArrowRect;

    public override void Load()
    {
        Logger = Log;
        Logger.LogInfo("FishFinderBait loaded.");
        try
        {
            var harmony = new Harmony(PluginGuid);
            harmony.PatchAll(typeof(BaitPatches));
            harmony.PatchAll(typeof(UpdatePatches));
            harmony.PatchAll(typeof(LocalizationPatches));
            harmony.PatchAll(typeof(BaitUiPatches));
            Logger.LogInfo("Patches applied.");
        }
        catch (Exception e)
        {
            Logger.LogError("Patch failed: " + e);
        }
    }

    internal static void RegisterBait(BaitRegistry registry)
    {
        try
        {
            if (registry.Baits == null)
            {
                Logger.LogWarning("BaitRegistry.Baits is null; cannot register custom bait.");
                return;
            }
            if (registry.Baits.ContainsKey(BaitId))
            {
                Logger.LogInfo("Custom bait already registered.");
                return;
            }
            if (!registry.Baits.ContainsKey("BAIT-Compass-001"))
            {
                Logger.LogWarning("Compass bait not found; cannot register custom bait.");
                return;
            }

            var compass = registry.Baits["BAIT-Compass-001"];
            if (compass == null)
            {
                Logger.LogWarning("Compass bait is null; cannot register custom bait.");
                return;
            }

            var bait = ScriptableObject.CreateInstance<Bait>();
            bait.name = BaitId;
            bait.BaitId = BaitId;
            bait.Type = BaitType.Environmental;
            bait.ScalingSceneBaitEffect = PrepSceneBaitEffect.None;

            // Reuse the "favourite finder" fish icon when possible, otherwise the compass icon.
            Bait favourite = null;
            registry.Baits.TryGetValue("BAIT-FavouriteFinder-001", out favourite);
            bait.Icon = favourite != null && favourite.Icon != null ? favourite.Icon : compass.Icon;

            // Keep the same float field used by the compass as our detection radius.
            var compassEffect = compass.Effect == null ? null : compass.Effect.TryCast<CompassBaitEffect>();
            if (compassEffect != null && compassEffect.TreasureDetectionDistance > 0f)
                DetectionDistance = Mathf.Max(compassEffect.TreasureDetectionDistance, 30f);

            var effect = new CompassBaitEffect();
            effect.TreasureDetectionDistance = DetectionDistance;
            CustomEffect = effect;
            bait.Effect = effect.Cast<IBaitEffect>();

            // Copy localization data from the compass so Unity Localization has valid values.
            bait.localizedDisplayName = compass.localizedDisplayName;
            bait.localizedDescription = compass.localizedDescription;

            registry.Baits.Add(BaitId, bait);
            Logger.LogInfo($"Registered custom bait '{BaitId}', detection distance = {DetectionDistance}.");
        }
        catch (Exception e)
        {
            Logger.LogError("RegisterBait failed: " + e);
        }
    }

    internal static void UnlockBait()
    {
        try
        {
            var bm = BaitManager.Instance;
            if (bm == null)
            {
                Logger.LogWarning("BaitManager.Instance is null; custom bait not unlocked.");
                return;
            }
            if (!bm.IsBaitUnlocked(BaitId))
            {
                bm.UnlockBait(BaitId);
                Logger.LogInfo("Custom bait unlocked.");
            }
        }
        catch (Exception e)
        {
            Logger.LogError("UnlockBait failed: " + e);
        }
    }

    internal static void UpdateLoop()
    {
        try
        {
            var bm = BaitManager.Instance;
            if (bm != null && !bm.IsBaitUnlocked(BaitId))
            {
                try { bm.UnlockBait(BaitId); }
                catch { }
            }

            bool equipped = bm != null && bm.IsBaitEquipped(BaitId);

            if (!equipped)
            {
                if (CurrentTarget != null)
                {
                    CurrentTarget = null;
                    SetFishTarget(null);
                }
                return;
            }

            EnsureArrow();

            if (Time.time < NextScanTime)
                return;
            NextScanTime = Time.time + 0.25f;

            var target = FindNearestUndiscoveredFish();
            CurrentTarget = target;
            SetFishTarget(target);
        }
        catch (Exception e)
        {
            Logger.LogError("UpdateLoop failed: " + e);
        }
    }

    private static void EnsureArrow()
    {
        if (Arrow != null && ArrowRect != null)
            return;

        if (Arrow == null)
        {
            var all = Resources.FindObjectsOfTypeAll<HookLocatorArrowUI>();
            HookLocatorArrowUI template = null;
            foreach (var a in all)
            {
                if (a == null || a.gameObject == null) continue;
                if (a.gameObject.name.Contains("Compass"))
                {
                    template = a;
                    break;
                }
            }
            if (template == null)
            {
                Logger.LogWarning("No compass locator arrow UI found; cannot create fish arrow.");
                return;
            }

            var parent = template.transform.parent;
            // The fishing HUD container is hidden while docked. Parent the clone to the
            // always-active HUD root instead so the arrow works whenever the bait is equipped.
            var hudRoot = parent.parent != null ? parent.parent : parent;
            var go = UnityEngine.Object.Instantiate(template.gameObject, hudRoot);
            go.name = "Fish Finder Hook Locator Arrow UI";
            go.SetActive(true);
            var ui = go.GetComponent<HookLocatorArrowUI>();
            if (ui == null)
            {
                Logger.LogWarning("Cloned arrow UI has no HookLocatorArrowUI component.");
                return;
            }

            // LocatorType has no Fish value (Treasure=0, Cloth=1). Use 2 as a private key.
            WriteIntAt(ui, 0x40, 2);
            Arrow = ui;

            // Make sure the dictionary has our key before the arrow's LateUpdate runs.
            var fm = FishingManager.Instance;
            if (fm != null)
                fm.SetLocatorTarget((LocatorType)2, null);
        }

        if (ArrowRect == null)
            CreateScreenArrow(Arrow);

        Logger.LogInfo("Fish finder arrow UI created (locator=2).");
    }

    private static unsafe void CreateScreenArrow(HookLocatorArrowUI template)
    {
        Sprite sprite = null;
        IntPtr gPtr = *(IntPtr*)((byte*)template.Pointer.ToPointer() + 0x20);
        if (gPtr != IntPtr.Zero)
        {
            var graphics = new GameObject(gPtr);
            var images = graphics.GetComponentsInChildren<Image>(true);
            foreach (var im in images)
            {
                if (im != null && im.sprite != null)
                {
                    sprite = im.sprite;
                    break;
                }
            }
        }
        if (sprite == null)
            Logger.LogWarning("Could not find an arrow sprite; the indicator will be a plain square.");

        var canvasGo = new GameObject("Fish Finder Arrow Canvas");
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 500;

        var arrowGo = new GameObject("Fish Finder Arrow");
        arrowGo.transform.SetParent(canvasGo.transform, false);
        var img = arrowGo.AddComponent<Image>();
        img.sprite = sprite;
        img.raycastTarget = false;
        img.preserveAspect = true;

        var rect = img.rectTransform;
        rect.sizeDelta = new Vector2(80f, 80f);
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        arrowGo.SetActive(false);

        ArrowImage = img;
        ArrowRect = rect;
        Logger.LogInfo("Screen-space fish arrow created.");
    }

    internal static void UpdateArrowPosition()
    {
        if (ArrowRect == null)
            return;
        if (CurrentTarget == null)
        {
            ArrowRect.gameObject.SetActive(false);
            return;
        }

        var cam = Camera.main;
        if (cam == null)
        {
            ArrowRect.gameObject.SetActive(false);
            return;
        }

        Vector3 sp = cam.WorldToScreenPoint(CurrentTarget.position);
        Vector2 center = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        bool behind = sp.z < 0f;
        Vector2 screenPos = new Vector2(sp.x, sp.y);
        if (behind) screenPos = center * 2f - screenPos;

        Vector2 dir = screenPos - center;
        if (dir.sqrMagnitude < 1f) dir = Vector2.up;

        const float margin = 90f;
        bool onScreen = !behind && sp.x > margin && sp.x < Screen.width - margin &&
                        sp.y > margin && sp.y < Screen.height - margin;

        Vector2 pos;
        if (onScreen)
        {
            pos = screenPos + dir.normalized * 55f;
        }
        else
        {
            float angle = Mathf.Atan2(dir.y, dir.x);
            pos = center + new Vector2(
                Mathf.Cos(angle) * (Screen.width * 0.5f - margin),
                Mathf.Sin(angle) * (Screen.height * 0.5f - margin));
        }

        ArrowRect.position = new Vector3(pos.x, pos.y, 0f);
        float rot = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg - 90f;
        ArrowRect.rotation = Quaternion.Euler(0f, 0f, rot);
        ArrowRect.gameObject.SetActive(true);
    }

    private static void SetFishTarget(Transform target)
    {
        var fm = FishingManager.Instance;
        if (fm == null)
            return;
        fm.SetLocatorTarget((LocatorType)2, target);
    }

    private static Transform FindNearestUndiscoveredFish()
    {
        var save = GetFishSaveData();
        if (save == null)
        {
            Logger.LogWarning("Fish save data is unavailable.");
            return null;
        }

        Camera cam = Camera.main;
        var fm = FishingManager.Instance;
        Vector3 origin;
        if (cam != null) origin = cam.transform.position;
        else if (fm != null) origin = fm.transform.position;
        else return null;

        float bestSqr = DetectionDistance * DetectionDistance;
        Transform best = null;

        // Keep the current target until it swims well out of range, so the arrow does
        // not flicker when a fish crosses the detection boundary.
        if (CurrentTarget != null)
        {
            var currentHolder = CurrentTarget.gameObject.GetComponent<FishInfoHolder>();
            if (currentHolder != null && IsUndiscovered(currentHolder, save))
            {
                float currentSqr = (CurrentTarget.position - origin).sqrMagnitude;
                if (currentSqr <= bestSqr * 2.25f)
                    return CurrentTarget;
            }
        }

        var holders = Resources.FindObjectsOfTypeAll<FishInfoHolder>();
        foreach (var h in holders)
        {
            if (h == null || h.FishInfo == null) continue;
            var go = h.gameObject;
            if (go == null || !go.scene.IsValid() || !go.activeInHierarchy) continue;

            float sqr = (go.transform.position - origin).sqrMagnitude;
            if (sqr > bestSqr) continue;

            if (!IsUndiscovered(h, save)) continue;

            bestSqr = sqr;
            best = go.transform;
        }

        return best;
    }

    private static bool IsUndiscovered(FishInfoHolder holder, Il2CppDictionary save)
    {
        string itemId;
        try { itemId = holder.FishInfo.GetItemID(); }
        catch { return false; }
        if (string.IsNullOrEmpty(itemId)) return false;

        if (!save.ContainsKey(itemId)) return true;
        var species = save[itemId];
        if (species == null) return true;
        if (!species.HasBeenEncountered) return true;

        string variantId = holder.fishVariant_ID;
        if (string.IsNullOrEmpty(variantId)) return false;
        if (!species.HasEncounteredVariant(variantId)) return true;

        string paletteId = null;
        try
        {
            var palette = holder.GetCurrentFishInfoPalette();
            if (palette != null) paletteId = palette.paletteID;
        }
        catch { }

        try
        {
            ItemPaletteCollection collection = holder.FishInfo.GetFishPaletteCollection(variantId);
            var configured = collection == null ? null : collection.GetPaletteIDsFromCollection();
            if (!species.HasEncounteredVariantPalette(variantId, paletteId, configured == null ? null : configured.TryCast<Il2CppSystem.Collections.Generic.IEnumerable<string>>()))
                return true;
        }
        catch
        {
            // If the game API cannot answer, fall back to our own list check.
            return !HasDiscoveredPalette(species, variantId, paletteId);
        }

        return false;
    }

    private static bool HasDiscoveredPalette(FishSpeciesSaveData species, string variantId, string paletteId)
    {
        if (species.VariantPaletteIds == null) return false;
        if (!species.VariantPaletteIds.ContainsKey(variantId)) return false;
        var list = species.VariantPaletteIds[variantId];
        if (list == null) return false;

        string wanted = string.IsNullOrEmpty(paletteId) ? "None" : paletteId;
        foreach (var id in list)
        {
            if (id == wanted) return true;
            if ((id == "Default" && wanted == "None") || (id == "None" && wanted == "Default")) return true;
        }
        return false;
    }

    private static Il2CppDictionary GetFishSaveData()
    {
        try
        {
            var psm = PlayerSaveManager.Instance;
            if (psm == null || psm.SaveData == null) return null;
            var fishData = psm.SaveData.FishCollectionSaveData;
            if (fishData == null) return null;
            return fishData.AllFishSpeciesSaveData;
        }
        catch (Exception e)
        {
            Logger.LogError("GetFishSaveData failed: " + e);
            return null;
        }
    }

    internal static unsafe int ReadIntAt(Il2CppObjectBase obj, int offset)
    {
        return *(int*)((byte*)obj.Pointer.ToPointer() + offset);
    }

    private static unsafe void WriteIntAt(Il2CppObjectBase obj, int offset, int value)
    {
        *(int*)((byte*)obj.Pointer.ToPointer() + offset) = value;
    }
}

[HarmonyPatch]
internal static class BaitPatches
{
    [HarmonyPatch(typeof(BaitRegistry), "Awake")]
    [HarmonyPostfix]
    private static void BaitRegistryAwakePostfix(BaitRegistry __instance)
    {
        Plugin.RegisterBait(__instance);
    }

    [HarmonyPatch(typeof(BaitManager), "Start")]
    [HarmonyPostfix]
    private static void BaitManagerStartPostfix()
    {
        Plugin.UnlockBait();
    }

    [HarmonyPatch(typeof(BaitManager), "ApplyBaitEffect")]
    [HarmonyPrefix]
    private static bool ApplyBaitEffectPrefix(Bait bait)
    {
        if (bait != null && bait.BaitId == Plugin.BaitId)
        {
            Plugin.CurrentTarget = null;
            Plugin.NextScanTime = 0f;
            return false;
        }
        return true;
    }

    [HarmonyPatch(typeof(BaitManager), "RemoveAppliedBaitEffect")]
    [HarmonyPrefix]
    private static bool RemoveAppliedBaitEffectPrefix(Bait bait)
    {
        if (bait != null && bait.BaitId == Plugin.BaitId)
        {
            Plugin.CurrentTarget = null;
            var fm = FishingManager.Instance;
            if (fm != null) fm.SetLocatorTarget((LocatorType)2, null);
            return false;
        }
        return true;
    }
}

[HarmonyPatch]
internal static class UpdatePatches
{
    [HarmonyPatch(typeof(BaitManager), "ObservedUpdate")]
    [HarmonyPostfix]
    private static void BaitManagerObservedUpdatePostfix()
    {
        Plugin.UpdateLoop();
    }

    [HarmonyPatch(typeof(HookLocatorArrowUI), "ObservedLateUpdate")]
    [HarmonyPostfix]
    private static void HookLocatorArrowUILatePostfix(HookLocatorArrowUI __instance)
    {
        try
        {
            if (__instance == null || __instance.gameObject == null) return;
            if (!__instance.gameObject.name.Contains("Fish Finder")) return;

            // The arrow UI updates every frame even while docked, unlike BaitManager.
            Plugin.UpdateLoop();
            Plugin.UpdateArrowPosition();
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError("ArrowLateUpdate failed: " + e);
        }
    }
}

[HarmonyPatch]
internal static class LocalizationPatches
{
    [HarmonyPatch(typeof(Bait), "get_DisplayName")]
    [HarmonyPrefix]
    private static bool DisplayNamePrefix(Bait __instance, ref string __result)
    {
        if (__instance != null && __instance.BaitId == Plugin.BaitId)
        {
            __result = Plugin.BaitDisplayName;
            return false;
        }
        return true;
    }

    [HarmonyPatch(typeof(Bait), "get_Description")]
    [HarmonyPrefix]
    private static bool DescriptionPrefix(Bait __instance, ref string __result)
    {
        if (__instance != null && __instance.BaitId == Plugin.BaitId)
        {
            __result = Plugin.BaitDescription;
            return false;
        }
        return true;
    }
}

[HarmonyPatch]
internal static class BaitUiPatches
{
    [HarmonyPatch(typeof(BaitUIGridSlot), "SetContent")]
    [HarmonyPostfix]
    private static void SetContentPostfix(BaitUIGridSlot __instance, Bait content)
    {
        if (content == null || content.BaitId != Plugin.BaitId) return;
        if (__instance != null && __instance.TitleText != null)
            __instance.TitleText.text = Plugin.BaitDisplayName;
    }

    [HarmonyPatch(typeof(BaitUIInfoDisplay), "SetBait")]
    [HarmonyPostfix]
    private static void SetBaitPostfix(BaitUIInfoDisplay __instance, Bait bait)
    {
        if (bait == null || bait.BaitId != Plugin.BaitId) return;
        if (__instance == null) return;
        if (__instance.Title != null)
            __instance.Title.text = Plugin.BaitDisplayName;
        if (__instance.Description != null)
            __instance.Description.text = Plugin.BaitDescription;
    }

    [HarmonyPatch(typeof(BaitUIEquipBar), "SetSlot")]
    [HarmonyPostfix]
    private static void SetSlotPostfix(BaitUIEquipBar __instance, BaitSlotIndex slotIndex, Bait bait)
    {
        if (bait == null || bait.BaitId != Plugin.BaitId || __instance == null) return;
        var slot = __instance.GetSlotFromIndex(slotIndex);
        if (slot != null && slot.TitleText != null)
            slot.TitleText.text = Plugin.BaitDisplayName;
    }
}
