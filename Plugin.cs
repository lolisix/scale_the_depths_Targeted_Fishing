using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Events;
using UnityEngine.UI;
using Il2CppDictionary = Il2CppSystem.Collections.Generic.Dictionary<string, FishSpeciesSaveData>;
using Il2CppStringList = Il2CppSystem.Collections.Generic.List<string>;

namespace FishFinderBait;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public class Plugin : BasePlugin
{
    public const string PluginGuid = "com.lecoo.scalethedepths.fishfinderbait";
    public const string PluginName = "Fish Finder Bait";
    public const string PluginVersion = "0.2.0";

    public const string BaitId = "BAIT-FishFinder-001";
    public const string BaitDisplayName = "鱼群探测器";
    public const string BaitDescription = "装备后，水下会显示一个箭头，指向附近尚未发现的鱼或尚未发现的颜色变种。";

    public const string TargetBaitId = "BAIT-TargetFishFinder-001";
    public const string TargetBaitDisplayName = "定向鱼探";
    public const string TargetBaitDescription = "装备后，箭头会指向你在图鉴中选择的那种鱼，或那种鱼指定的颜色变种。";

    internal static ManualLogSource Logger = null!;

    // The effect instances attached to our custom baits. They are only carriers; their
    // ApplyEffect/RemoveEffect are never called because BaitManager.ApplyBaitEffect
    // is intercepted for our bait ids.
    internal static CompassBaitEffect CustomEffect;
    internal static CompassBaitEffect TargetCustomEffect;
    internal static float DetectionDistance = 30f;
    internal static float TargetDetectionDistance = 50f;

    internal static HookLocatorArrowUI Arrow;
    internal static HookLocatorArrowUI TargetArrow;
    internal static Image ArrowImage;
    internal static Image TargetArrowImage;
    internal static Transform CurrentTarget;
    internal static Transform TargetCurrentTarget;
    internal static float NextScanTime;
    internal static float TargetNextScanTime;
    internal static int LastUpdateFrame;

    // Target selected from the almanac.
    internal static string TargetItemId;
    internal static string TargetVariantId;
    internal static string TargetPaletteId;
    internal static string TargetName;

    // Almanac selection panel.
    internal static GameObject AlmanacPanel;
    internal static TextMeshProUGUI AlmanacStatusText;
    internal static UnityAction TrackFishAction;
    internal static UnityAction TrackColorAction;

    public override void Load()
    {
        Logger = Log;
        Logger.LogInfo("FishFinderBait loaded.");
        try
        {
            TrackFishAction = DelegateSupport.ConvertDelegate<UnityAction>(new Action(TrackCurrentFish));
            TrackColorAction = DelegateSupport.ConvertDelegate<UnityAction>(new Action(TrackCurrentColor));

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

    internal static bool IsCustomBait(string baitId)
    {
        return baitId == BaitId || baitId == TargetBaitId;
    }

    internal static string GetBaitDisplayName(string baitId)
    {
        if (baitId == BaitId) return BaitDisplayName;
        if (baitId == TargetBaitId) return TargetBaitDisplayName;
        return null;
    }

    internal static string GetBaitDescription(string baitId)
    {
        if (baitId == BaitId) return BaitDescription;
        if (baitId == TargetBaitId) return TargetBaitDescription;
        return null;
    }

    internal static void RegisterBait(BaitRegistry registry)
    {
        try
        {
            if (registry.Baits == null)
            {
                Logger.LogWarning("BaitRegistry.Baits is null; cannot register custom baits.");
                return;
            }
            if (!registry.Baits.ContainsKey("BAIT-Compass-001"))
            {
                Logger.LogWarning("Compass bait not found; cannot register custom baits.");
                return;
            }

            var compass = registry.Baits["BAIT-Compass-001"];
            if (compass == null)
            {
                Logger.LogWarning("Compass bait is null; cannot register custom baits.");
                return;
            }

            Bait favourite = null;
            registry.Baits.TryGetValue("BAIT-FavouriteFinder-001", out favourite);
            var fishIcon = favourite != null && favourite.Icon != null ? favourite.Icon : compass.Icon;

            var compassEffect = compass.Effect == null ? null : compass.Effect.TryCast<CompassBaitEffect>();
            if (compassEffect != null && compassEffect.TreasureDetectionDistance > 0f)
                DetectionDistance = Mathf.Max(compassEffect.TreasureDetectionDistance, 30f);

            RegisterOne(registry, compass, BaitId, fishIcon, DetectionDistance, out CustomEffect);
            RegisterOne(registry, compass, TargetBaitId, compass.Icon, TargetDetectionDistance, out TargetCustomEffect);
        }
        catch (Exception e)
        {
            Logger.LogError("RegisterBait failed: " + e);
        }
    }

    private static void RegisterOne(BaitRegistry registry, Bait compass, string baitId, Sprite icon, float distance, out CompassBaitEffect effect)
    {
        effect = null;
        if (registry.Baits.ContainsKey(baitId))
        {
            Logger.LogInfo($"Custom bait '{baitId}' already registered.");
            return;
        }

        var bait = ScriptableObject.CreateInstance<Bait>();
        bait.name = baitId;
        bait.BaitId = baitId;
        bait.Type = BaitType.Environmental;
        bait.ScalingSceneBaitEffect = PrepSceneBaitEffect.None;
        bait.Icon = icon;

        var eff = new CompassBaitEffect();
        eff.TreasureDetectionDistance = distance;
        effect = eff;
        bait.Effect = eff.Cast<IBaitEffect>();

        // Copy localization data from the compass so Unity Localization has valid values.
        bait.localizedDisplayName = compass.localizedDisplayName;
        bait.localizedDescription = compass.localizedDescription;

        registry.Baits.Add(baitId, bait);
        Logger.LogInfo($"Registered custom bait '{baitId}', detection distance = {distance}.");
    }

    internal static void UnlockBait()
    {
        try
        {
            var bm = BaitManager.Instance;
            if (bm == null)
            {
                Logger.LogWarning("BaitManager.Instance is null; custom baits not unlocked.");
                return;
            }
            UnlockOne(bm, BaitId);
            UnlockOne(bm, TargetBaitId);
        }
        catch (Exception e)
        {
            Logger.LogError("UnlockBait failed: " + e);
        }
    }

    private static void UnlockOne(BaitManager bm, string baitId)
    {
        if (!bm.IsBaitUnlocked(baitId))
        {
            bm.UnlockBait(baitId);
            Logger.LogInfo($"Custom bait '{baitId}' unlocked.");
        }
    }

    internal static void UpdateLoop()
    {
        try
        {
            if (LastUpdateFrame == Time.frameCount)
                return;
            LastUpdateFrame = Time.frameCount;

            var bm = BaitManager.Instance;
            if (bm != null)
            {
                if (!bm.IsBaitUnlocked(BaitId)) { try { bm.UnlockBait(BaitId); } catch { } }
                if (!bm.IsBaitUnlocked(TargetBaitId)) { try { bm.UnlockBait(TargetBaitId); } catch { } }
            }

            UpdateAlmanacPanel();
            UpdateFishFinder(bm);
            UpdateTargetFinder(bm);
            UpdateArrowPositions();
        }
        catch (Exception e)
        {
            Logger.LogError("UpdateLoop failed: " + e);
        }
    }

    private static void UpdateFishFinder(BaitManager bm)
    {
        bool equipped = bm != null && bm.IsBaitEquipped(BaitId);
        if (!equipped)
        {
            CurrentTarget = null;
            return;
        }

        EnsureArrow();
        if (Time.time < NextScanTime)
            return;
        NextScanTime = Time.time + 0.25f;

        CurrentTarget = FindNearestUndiscoveredFish();
    }

    private static void UpdateTargetFinder(BaitManager bm)
    {
        bool equipped = bm != null && bm.IsBaitEquipped(TargetBaitId);
        if (!equipped)
        {
            TargetCurrentTarget = null;
            return;
        }

        EnsureTargetArrow();
        if (Time.time < TargetNextScanTime)
            return;
        TargetNextScanTime = Time.time + 0.25f;

        var target = FindTargetFish();
        if (target != TargetCurrentTarget)
            Logger.LogInfo(target == null ? "No matching target fish in range." : "Target arrow targeting: " + target.name);
        TargetCurrentTarget = target;
    }

    private static void EnsureArrow()
    {
        if (Arrow == null)
        {
            Arrow = CreateArrowClone("Fish Finder Hook Locator Arrow UI", 2);
            if (Arrow == null) return;
            Logger.LogInfo("Fish finder arrow UI created (locator=2).");
        }
        if (ArrowImage == null)
            ArrowImage = CreateScreenArrow(Arrow, "Fish Finder Arrow Canvas", "Fish Finder Arrow",
                new Color(1f, 0.35f, 0.35f, 0.95f), 500);
    }

    private static void EnsureTargetArrow()
    {
        if (TargetArrow == null)
        {
            TargetArrow = CreateArrowClone("Target Fish Finder Hook Locator Arrow UI", 3);
            if (TargetArrow == null) return;
            Logger.LogInfo("Target fish finder arrow UI created (locator=3).");
        }
        if (TargetArrowImage == null)
            TargetArrowImage = CreateScreenArrow(TargetArrow, "Target Fish Finder Arrow Canvas", "Target Fish Finder Arrow",
                new Color(0.3f, 0.9f, 1f, 0.95f), 501);
    }

    private static HookLocatorArrowUI CreateArrowClone(string name, int locatorId)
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
            return null;
        }

        var parent = template.transform.parent;
        if (parent == null) return null;
        // The fishing HUD container is hidden while docked. Parent the clone to the
        // always-active HUD root instead so the arrow works whenever the bait is equipped.
        var hudRoot = parent.parent != null ? parent.parent : parent;
        var go = UnityEngine.Object.Instantiate(template.gameObject, hudRoot);
        go.name = name;
        go.SetActive(true);
        var ui = go.GetComponent<HookLocatorArrowUI>();
        if (ui == null)
        {
            Logger.LogWarning("Cloned arrow UI has no HookLocatorArrowUI component.");
            return null;
        }

        // LocatorType has no Fish value (Treasure=0, Cloth=1). Use 2/3 as private keys.
        WriteIntAt(ui, 0x40, locatorId);
        var fm = FishingManager.Instance;
        if (fm != null)
            fm.SetLocatorTarget((LocatorType)locatorId, null);
        return ui;
    }

    private static unsafe Image CreateScreenArrow(HookLocatorArrowUI template, string canvasName, string arrowName, Color color, int sortingOrder)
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

        var canvasGo = new GameObject(canvasName);
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = sortingOrder;

        var arrowGo = new GameObject(arrowName);
        arrowGo.transform.SetParent(canvasGo.transform, false);
        var img = arrowGo.AddComponent<Image>();
        img.sprite = sprite;
        img.raycastTarget = false;
        img.preserveAspect = true;
        img.color = Color.white;

        var rect = img.rectTransform;
        rect.sizeDelta = arrowName.Contains("Target") ? new Vector2(120f, 120f) : new Vector2(110f, 110f);
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = Vector2.zero;

        if (arrowName.Contains("Target"))
        {
            var outline = arrowGo.AddComponent<Outline>();
            outline.effectColor = new Color(0.3f, 0.9f, 1f, 1f);
            outline.effectDistance = new Vector2(6f, 6f);
        }

        arrowGo.SetActive(false);

        Logger.LogInfo($"Screen-space arrow '{arrowName}' created.");
        return img;
    }

    internal static void UpdateArrowPositions()
    {
        UpdateOneArrow(ArrowImage, CurrentTarget, 55f);
        UpdateOneArrow(TargetArrowImage, TargetCurrentTarget, 55f);
    }

    private static Camera GetWorldCamera()
    {
        var cam = Camera.main;
        if (cam != null) return cam;

        var cameras = Camera.allCameras;
        Camera best = null;
        foreach (var c in cameras)
        {
            if (c == null || !c.isActiveAndEnabled) continue;
            if (best == null || c.depth > best.depth) best = c;
        }
        return best;
    }

    private static void UpdateOneArrow(Image image, Transform target, float offset)
    {
        if (image == null) return;
        var rect = image.rectTransform;
        if (rect == null) return;

        if (target == null)
        {
            rect.gameObject.SetActive(false);
            return;
        }

        var cam = GetWorldCamera();
        if (cam == null)
        {
            rect.gameObject.SetActive(false);
            return;
        }

        Vector3 sp = cam.WorldToScreenPoint(target.position);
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
            pos = screenPos + dir.normalized * offset;
        }
        else
        {
            float angle = Mathf.Atan2(dir.y, dir.x);
            pos = center + new Vector2(
                Mathf.Cos(angle) * (Screen.width * 0.5f - margin),
                Mathf.Sin(angle) * (Screen.height * 0.5f - margin));
        }

        rect.anchoredPosition = new Vector2(pos.x - Screen.width * 0.5f, pos.y - Screen.height * 0.5f);
        float rot = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg - 90f;
        rect.rotation = Quaternion.Euler(0f, 0f, rot);
        rect.gameObject.SetActive(true);
    }

    private static Transform FindNearestUndiscoveredFish()
    {
        var save = GetFishSaveData();
        if (save == null)
        {
            Logger.LogWarning("Fish save data is unavailable.");
            return null;
        }

        Camera cam = GetWorldCamera();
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

    private static Transform FindTargetFish()
    {
        if (string.IsNullOrEmpty(TargetItemId))
            return null;

        Camera cam = GetWorldCamera();
        var fm = FishingManager.Instance;
        Vector3 origin;
        if (cam != null) origin = cam.transform.position;
        else if (fm != null) origin = fm.transform.position;
        else return null;

        float bestSqr = TargetDetectionDistance * TargetDetectionDistance;
        Transform best = null;

        if (TargetCurrentTarget != null)
        {
            var currentHolder = TargetCurrentTarget.gameObject.GetComponent<FishInfoHolder>();
            if (currentHolder != null && MatchesTarget(currentHolder))
            {
                float currentSqr = (TargetCurrentTarget.position - origin).sqrMagnitude;
                if (currentSqr <= bestSqr * 2.25f)
                    return TargetCurrentTarget;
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
            if (!MatchesTarget(h)) continue;

            bestSqr = sqr;
            best = go.transform;
        }

        return best;
    }

    private static bool MatchesTarget(FishInfoHolder holder)
    {
        if (holder == null || holder.FishInfo == null) return false;

        string itemId;
        try { itemId = holder.FishInfo.GetItemID(); }
        catch { return false; }
        if (itemId != TargetItemId) return false;

        if (!string.IsNullOrEmpty(TargetVariantId) && holder.fishVariant_ID != TargetVariantId)
            return false;

        if (!string.IsNullOrEmpty(TargetPaletteId))
        {
            string paletteId = null;
            try
            {
                var palette = holder.GetCurrentFishInfoPalette();
                if (palette != null) paletteId = palette.paletteID;
            }
            catch { }

            if (!PaletteIdsEqual(paletteId, TargetPaletteId))
                return false;
        }

        return true;
    }

    private static string NormalizePaletteId(string id)
    {
        return string.IsNullOrEmpty(id) || id == "Default" ? "None" : id;
    }

    private static bool PaletteIdsEqual(string a, string b)
    {
        return NormalizePaletteId(a) == NormalizePaletteId(b);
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

        string wanted = NormalizePaletteId(paletteId);
        foreach (var id in list)
        {
            if (NormalizePaletteId(id) == wanted) return true;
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

    // ---------- Almanac selection panel ----------

    private static AlmanacUIFishPage FindActiveFishPage()
    {
        var pages = Resources.FindObjectsOfTypeAll<AlmanacUIFishPage>();
        foreach (var p in pages)
        {
            if (p != null && p.isActiveAndEnabled)
                return p;
        }
        return null;
    }

    internal static void UpdateAlmanacPanel()
    {
        try
        {
            var almanac = AlmanacUI.Instance;
            bool shouldShow = almanac != null && almanac.IsOpen && FindActiveFishPage() != null;
            if (!shouldShow)
            {
                if (AlmanacPanel != null && AlmanacPanel.activeSelf)
                    AlmanacPanel.SetActive(false);
                return;
            }

            if (AlmanacPanel == null)
                CreateAlmanacPanel();
            if (AlmanacPanel == null)
                return;
            if (!AlmanacPanel.activeSelf)
                AlmanacPanel.SetActive(true);

            var keyboard = Keyboard.current;
            if (keyboard != null)
            {
                if (keyboard.f7Key.wasPressedThisFrame) TrackCurrentFish();
                if (keyboard.f8Key.wasPressedThisFrame) TrackCurrentColor();
            }

            UpdateAlmanacStatus();
        }
        catch (Exception e)
        {
            Logger.LogError("UpdateAlmanacPanel failed: " + e);
        }
    }

    private static void CreateAlmanacPanel()
    {
        var page = FindActiveFishPage();
        TMP_FontAsset font = null;
        if (page != null)
        {
            try
            {
                var tmp = page.GetComponentInChildren<TextMeshProUGUI>(true);
                if (tmp != null) font = tmp.font;
            }
            catch { }
        }
        if (font == null)
        {
            try { font = TMP_Settings.defaultFontAsset; } catch { }
        }

        var canvasGo = new GameObject("Fish Finder Almanac Canvas");
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 700;
        canvasGo.AddComponent<GraphicRaycaster>();
        UnityEngine.Object.DontDestroyOnLoad(canvasGo);

        var panelGo = new GameObject("Fish Finder Almanac Panel");
        panelGo.transform.SetParent(canvasGo.transform, false);
        var pimg = panelGo.AddComponent<Image>();
        pimg.color = new Color(0.05f, 0.07f, 0.1f, 0.92f);

        var prt = panelGo.GetComponent<RectTransform>();
        prt.anchorMin = new Vector2(0f, 0f);
        prt.anchorMax = new Vector2(0f, 0f);
        prt.pivot = new Vector2(0f, 0f);
        prt.anchoredPosition = new Vector2(20f, 20f);
        prt.sizeDelta = new Vector2(470f, 150f);

        CreatePanelButton(panelGo.transform, "Track Fish", "追踪此鱼",
            new Vector2(12f, 88f), new Vector2(215f, 48f), TrackFishAction, font);
        CreatePanelButton(panelGo.transform, "Track Color", "追踪此颜色",
            new Vector2(240f, 88f), new Vector2(215f, 48f), TrackColorAction, font);

        AlmanacStatusText = CreatePanelText(panelGo.transform, "Status", "",
            new Vector2(12f, 8f), new Vector2(446f, 72f), font, 20f);

        AlmanacPanel = panelGo;
        AlmanacPanel.SetActive(false);
        Logger.LogInfo("Almanac tracking panel created.");
    }

    private static void CreatePanelButton(Transform parent, string name, string label, Vector2 pos, Vector2 size, UnityAction onClick, TMP_FontAsset font)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var img = go.AddComponent<Image>();
        img.color = new Color(0.16f, 0.35f, 0.5f, 0.95f);

        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(0f, 0f);
        rt.pivot = new Vector2(0f, 0f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;

        var btn = go.AddComponent<Button>();
        btn.targetGraphic = img;
        if (onClick != null)
            btn.onClick.AddListener(onClick);

        var labelGo = new GameObject("Label");
        labelGo.transform.SetParent(go.transform, false);
        var tmp = labelGo.AddComponent<TextMeshProUGUI>();
        var lrt = labelGo.GetComponent<RectTransform>();
        lrt.anchorMin = Vector2.zero;
        lrt.anchorMax = Vector2.one;
        lrt.offsetMin = Vector2.zero;
        lrt.offsetMax = Vector2.zero;

        tmp.text = label;
        if (font != null) tmp.font = font;
        tmp.fontSize = 22f;
        tmp.color = Color.white;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.raycastTarget = false;
    }

    private static TextMeshProUGUI CreatePanelText(Transform parent, string name, string text, Vector2 pos, Vector2 size, TMP_FontAsset font, float fontSize)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var tmp = go.AddComponent<TextMeshProUGUI>();
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(0f, 0f);
        rt.pivot = new Vector2(0f, 0f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;

        tmp.text = text;
        if (font != null) tmp.font = font;
        tmp.fontSize = fontSize;
        tmp.color = Color.white;
        tmp.alignment = TextAlignmentOptions.TopLeft;
        tmp.raycastTarget = false;
        return tmp;
    }

    private static void UpdateAlmanacStatus()
    {
        if (AlmanacStatusText == null) return;

        if (string.IsNullOrEmpty(TargetItemId))
        {
            AlmanacStatusText.text = "尚未选择目标\n在鱼类页面选中一条鱼后点击上方按钮";
            return;
        }

        string name = string.IsNullOrEmpty(TargetName) ? TargetItemId : TargetName;
        if (string.IsNullOrEmpty(TargetVariantId))
            AlmanacStatusText.text = $"当前：{name}\n追踪该鱼的全部变种与颜色";
        else if (NormalizePaletteId(TargetPaletteId) == "None")
            AlmanacStatusText.text = $"当前：{name}\n{TargetVariantId} · 默认颜色";
        else
            AlmanacStatusText.text = $"当前：{name}\n{TargetVariantId} · {TargetPaletteId}";
    }

    private static void TrackCurrentFish()
    {
        try
        {
            var page = FindActiveFishPage();
            if (page == null) return;
            var entry = GetCurrentFishEntry(page);
            if (entry == null || entry.Source == null) return;

            TargetItemId = entry.Source.GetItemID();
            TargetVariantId = null;
            TargetPaletteId = null;
            TargetName = SafeGetSpeciesName(entry.Source);
            Logger.LogInfo($"Tracking fish species: {TargetItemId} ({TargetName})");
            UpdateAlmanacStatus();
        }
        catch (Exception e)
        {
            Logger.LogError("TrackCurrentFish failed: " + e);
        }
    }

    private static void TrackCurrentColor()
    {
        try
        {
            var page = FindActiveFishPage();
            if (page == null) return;
            var entry = GetCurrentFishEntry(page);
            if (entry == null || entry.Source == null) return;

            string variantId;
            string paletteId;
            if (!TryGetCurrentVariantPalette(page, out variantId, out paletteId))
                return;

            TargetItemId = entry.Source.GetItemID();
            TargetVariantId = variantId;
            TargetPaletteId = paletteId;
            TargetName = SafeGetSpeciesName(entry.Source);
            Logger.LogInfo($"Tracking fish color: {TargetItemId}, variant={TargetVariantId}, palette={TargetPaletteId}");
            UpdateAlmanacStatus();
        }
        catch (Exception e)
        {
            Logger.LogError("TrackCurrentColor failed: " + e);
        }
    }

    private static AlmanacFishEntry GetCurrentFishEntry(AlmanacUIFishPage page)
    {
        var entity = page.CurrentEntityOnDisplay;
        return entity == null ? null : entity.TryCast<AlmanacFishEntry>();
    }

    private static string SafeGetSpeciesName(Fish fish)
    {
        try
        {
            var display = fish.GetDisplayName("N/A");
            if (!string.IsNullOrEmpty(display)) return display;
        }
        catch { }
        try
        {
            var name = fish.GetFishSpeciesName();
            if (!string.IsNullOrEmpty(name)) return name;
        }
        catch { }
        try { return fish.GetItemID(); } catch { return "?"; }
    }

    private static unsafe bool TryGetCurrentVariantPalette(AlmanacUIFishPage page, out string variantId, out string paletteId)
    {
        variantId = null;
        paletteId = null;

        byte* basePtr = (byte*)page.Pointer.ToPointer();
        IntPtr listPtr = *(IntPtr*)(basePtr + 0xF8);
        int index = *(int*)(basePtr + 0x100);
        if (listPtr == IntPtr.Zero) return false;

        IntPtr items = *(IntPtr*)((byte*)listPtr + 0x10);
        int size = *(int*)((byte*)listPtr + 0x18);
        if (items == IntPtr.Zero || index < 0 || index >= size) return false;

        IntPtr elem = *(IntPtr*)((byte*)items + 0x20 + index * IntPtr.Size);
        if (elem == IntPtr.Zero) return false;

        variantId = ReadIl2CppString(*(IntPtr*)((byte*)elem + 0x10));
        IntPtr palettePtr = *(IntPtr*)((byte*)elem + 0x20);
        paletteId = palettePtr == IntPtr.Zero ? "None" : ReadIl2CppString(*(IntPtr*)((byte*)palettePtr + 0x20));
        return !string.IsNullOrEmpty(variantId);
    }

    private static unsafe void WriteIntAt(Il2CppObjectBase obj, int offset, int value)
    {
        *(int*)((byte*)obj.Pointer.ToPointer() + offset) = value;
    }

    private static unsafe string ReadIl2CppString(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return null;
        int len = *(int*)((byte*)ptr + 0x10);
        if (len <= 0 || len > 1000) return "";
        return new string((char*)((byte*)ptr + 0x14), 0, len);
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
        if (bait != null && Plugin.IsCustomBait(bait.BaitId))
        {
            if (bait.BaitId == Plugin.BaitId)
            {
                Plugin.CurrentTarget = null;
                Plugin.NextScanTime = 0f;
            }
            else
            {
                Plugin.TargetCurrentTarget = null;
                Plugin.TargetNextScanTime = 0f;
            }
            return false;
        }
        return true;
    }

    [HarmonyPatch(typeof(BaitManager), "RemoveAppliedBaitEffect")]
    [HarmonyPrefix]
    private static bool RemoveAppliedBaitEffectPrefix(Bait bait)
    {
        if (bait != null && Plugin.IsCustomBait(bait.BaitId))
        {
            if (bait.BaitId == Plugin.BaitId)
                Plugin.CurrentTarget = null;
            else
                Plugin.TargetCurrentTarget = null;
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

    [HarmonyPatch(typeof(FishingManager), "Update")]
    [HarmonyPostfix]
    private static void FishingManagerUpdatePostfix()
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
            Plugin.UpdateArrowPositions();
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
        var name = __instance == null ? null : Plugin.GetBaitDisplayName(__instance.BaitId);
        if (name != null)
        {
            __result = name;
            return false;
        }
        return true;
    }

    [HarmonyPatch(typeof(Bait), "get_Description")]
    [HarmonyPrefix]
    private static bool DescriptionPrefix(Bait __instance, ref string __result)
    {
        var description = __instance == null ? null : Plugin.GetBaitDescription(__instance.BaitId);
        if (description != null)
        {
            __result = description;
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
        if (content == null || __instance == null) return;
        var name = Plugin.GetBaitDisplayName(content.BaitId);
        if (name != null && __instance.TitleText != null)
            __instance.TitleText.text = name;
    }

    [HarmonyPatch(typeof(BaitUIInfoDisplay), "SetBait")]
    [HarmonyPostfix]
    private static void SetBaitPostfix(BaitUIInfoDisplay __instance, Bait bait)
    {
        if (bait == null || __instance == null) return;
        var name = Plugin.GetBaitDisplayName(bait.BaitId);
        if (name == null) return;
        if (__instance.Title != null)
            __instance.Title.text = name;
        if (__instance.Description != null)
            __instance.Description.text = Plugin.GetBaitDescription(bait.BaitId);
    }

    [HarmonyPatch(typeof(BaitUIEquipBar), "SetSlot")]
    [HarmonyPostfix]
    private static void SetSlotPostfix(BaitUIEquipBar __instance, BaitSlotIndex slotIndex, Bait bait)
    {
        if (bait == null || __instance == null) return;
        var name = Plugin.GetBaitDisplayName(bait.BaitId);
        if (name == null) return;
        var slot = __instance.GetSlotFromIndex(slotIndex);
        if (slot != null && slot.TitleText != null)
            slot.TitleText.text = name;
    }
}
