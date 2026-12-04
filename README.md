# 鱼群探测器 / 定向鱼探 (Fish Finder Bait)

《Scale the Depths / 深海刮刮乐》模组。

## 功能

模组新增两个环境类诱饵：

### 鱼群探测器

装备后，在 30 米范围内：

- 如果存在尚未在鱼图鉴中发现的鱼种、变种或颜色，屏幕上会显示一个红色箭头，指向最近的一条。
- 已经发现过的鱼种 / 变种 / 颜色不会触发箭头。
- 目标在屏幕内时，箭头显示在目标附近；目标在屏幕外时，箭头贴在屏幕边缘指示方向。

### 定向鱼探

装备后，在 50 米范围内，箭头会指向你在图鉴中选择的目标：

- 可以只选择「某种鱼」：箭头会指向该鱼种的所有变种与颜色中最接近的一条。
- 也可以选择「某种鱼的某种颜色」：箭头只指向该变种、该颜色的鱼。
- 箭头为红色，带青色描边，用来和「鱼群探测器」的箭头区分。

选择目标的方法：打开图鉴的「鱼类」页面，左下角会出现一个模组面板：

- 「追踪此鱼」：追踪当前选中的鱼种。
- 「追踪此颜色」：追踪当前预览的变种 / 颜色。
- 也可以按 `F7` / `F8` 分别执行上面两个按钮的功能（游戏窗口需要在前台）。

面板下方会显示当前选择的目标。选择会一直保留到关闭游戏；重新启动后需要重新选择。

## 依赖

- [BepInEx](https://github.com/bepinex/bepinex) 6.0.0-be.793（Unity IL2CPP win-x64），需自行安装至游戏根目录。

<!-- ## 已安装位置

- 插件：`BepInEx\plugins\FishFinderBait\FishFinderBait.dll`
- 源码：`_moddev\FishFinderBait\` -->

## 使用

1. 启动游戏。
2. 两个新诱饵会自动解锁。打开船上的诱饵站 / 诱饵装备栏，在「环境」分类中找到「鱼群探测器」和「定向鱼探」，装备到任意槽位。
3. 使用「定向鱼探」前，先在图鉴的鱼类页面选中目标，再点「追踪此鱼」或「追踪此颜色」。
4. 下水或开船后，附近若满足条件，箭头会出现。

## 构建

需要 .NET 6 SDK，并且本机游戏目录已经安装 BepInEx 6、至少启动过一次游戏（生成 `BepInEx\interop`）。

如果仓库就放在游戏目录内（例如 `<游戏目录>\_moddev\FishFinderBait`）：

```powershell
dotnet build "FishFinderBait.csproj" -c Release
```

如果仓库在别处，用 `GameRoot` 指定游戏目录：

```powershell
dotnet build "FishFinderBait.csproj" -c Release -p:GameRoot="E:\Steam\steamapps\common\Scale the Depths"
```

编译产物在 `bin\Release\net6.0\FishFinderBait.dll`，复制到 `<游戏目录>\BepInEx\plugins\FishFinderBait\`。

## 卸载

删除 `BepInEx\plugins\FishFinderBait\FishFinderBait.dll`。建议先在游戏中卸下这两个诱饵再卸载模组。

## 实现说明

- 鱼群探测器 ID：`BAIT-FishFinder-001`，检测距离 30。
- 定向鱼探 ID：`BAIT-TargetFishFinder-001`，检测距离 50。
- 两个诱饵在 `BaitRegistry.Awake` 后通过 `ScriptableObject.CreateInstance<Bait>()` 创建并加入注册表，在 `BaitManager.Start` 后自动解锁。
- 名称、描述通过 Harmony patch `Bait.get_DisplayName` / `Bait.get_Description`，并额外 patch 装备栏的 `BaitUIGridSlot.SetContent`、`BaitUIInfoDisplay.SetBait`、`BaitUIEquipBar.SetSlot` 返回中文。
- 图标：鱼群探测器复用「喜好鱼探」的鱼形图标；定向鱼探复用指南针图标。
- 「未发现」判定使用游戏存档 `FishCollectionSaveData` 中的 `FishSpeciesSaveData`：
  - 鱼种未记录 → 未发现
  - `HasBeenEncountered == false` → 未发现
  - `HasEncounteredVariant(variantId) == false` → 未发现
  - `HasEncounteredVariantPalette(variantId, paletteId, configuredPaletteIds) == false` → 未发现
  - 兜底使用 `VariantPaletteIds` 检查，`Default` 与 `None` 视为同一种默认颜色。
- 定向目标通过读取 `AlmanacUIFishPage` 的当前鱼、当前变种预览页（`variantPreviewPages`、`currentVariantPreviewPageIndex`）和 `ItemPalette.paletteID` 获得。
- 箭头使用独立的 Screen Space Overlay Canvas，通过 `anchoredPosition` 定位，每帧根据目标的世界坐标计算屏幕位置和旋转。
- 停靠时 `FishingManager.Update` 也会驱动更新，因此不需要下水也能看到箭头。
