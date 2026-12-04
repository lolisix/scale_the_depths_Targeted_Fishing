# 鱼群探测器 (Fish Finder Bait)

《Scale the Depths / 深海刮刮乐》模组。

## 功能

新增一个环境类诱饵「鱼群探测器」。装备后，在 30 米范围内：

- 如果存在尚未在鱼图鉴中发现的鱼种、变种或颜色，屏幕上会显示一个红色箭头，指向最近的一条。
- 已经发现过的鱼种 / 变种 / 颜色不会触发箭头。
- 目标在屏幕内时，箭头显示在目标附近；目标在屏幕外时，箭头贴在屏幕边缘指示方向。

## 依赖

- BepInEx 6.0.0-be.793（Unity IL2CPP win-x64），已随游戏目录安装。

## 已安装位置

- 插件：`BepInEx\plugins\FishFinderBait\FishFinderBait.dll`
- 源码：`_moddev\FishFinderBait\`

## 使用

1. 启动游戏。
2. 新诱饵会自动解锁。打开船上的诱饵站 / 诱饵装备栏，在「环境」分类中找到「鱼群探测器」，装备到任意槽位。
3. 下水或开船后，附近若有未发现的鱼，箭头会出现。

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

删除 `BepInEx\plugins\FishFinderBait\FishFinderBait.dll`。建议先在游戏中卸下该诱饵再卸载模组。

## 实现说明

- 诱饵 ID：`BAIT-FishFinder-001`
- 名称、描述通过 Harmony patch `Bait.get_DisplayName` / `Bait.get_Description` 返回中文。
- 图标复用「喜好鱼探」的鱼形图标。
- 检测距离为 30，取自指南针诱饵的检测距离。
- 「未发现」判定使用游戏存档 `FishCollectionSaveData` 中的 `FishSpeciesSaveData`：
  - 鱼种未记录 → 未发现
  - `HasBeenEncountered == false` → 未发现
  - `HasEncounteredVariant(variantId) == false` → 未发现
  - `HasEncounteredVariantPalette(variantId, paletteId, configuredPaletteIds) == false` → 未发现
- 箭头使用独立的 Screen Space Overlay Canvas，每帧根据目标的世界坐标计算屏幕位置和旋转。
