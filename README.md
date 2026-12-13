# GNH-SA 身体部位字段修复

修复「AI 智能漢化網絡（`auto.aitranslation.core`）」把 Sized Apparel 的非字符串字段
注入成中文后，导致的**智人私处不绘制、睾丸错位到躯干中心**。

- `packageId`：`gnh.cn.cys.sabodypartfix`
- 支持版本：**1.6 / 1.7**（net48 编译，一份 dll 两个引擎都能加载）
- 前置：Sized Apparel for RJW
- 作者：大赢经直插白皮赢道

---

## 症状

- 智人（Human）男女的**阴部 / 阴茎完全不绘制**
- **睾丸绘制在躯干中心**（看起来像跑到胸口）
- 乳房、乳头、肚脐一切正常
- **外星人种族完全不受影响**
- 日志里没有任何 SA 相关报错 —— **完全静默**

关掉 AI 翻译模组后立即恢复。

---

## 根因

AI 翻译在运行时做「XML 增量注入」，把译文写回 Def 字段。完整集启动日志里留了
**2,734 条**注入记录，其中 **508 次命中 `bodyPartOf`**
（类型是 `SizedApparel.SizedApparelBodyPartOf`，**是枚举，不是字符串**）。

枚举解析失败就回落到 `None`，之后 SA 的链路是：

```
MergeAndInitAddons()      把 def 的值原样传进 SizedApparelBodyPart
LinkAddonsToBones()       bone == null 时直接 continue，骨头永远补不上
UpdateOffsetsAndLayers()  bone == null → offset = Vector3.zero
```

→ Vagina / Penis 的偏移归零，画到躯干中心并被身体盖住（看不见）
→ Balls 同样归零（玩家看到的就是「睾丸跑到胸口」）
→ Breasts 的 `InitialPosition` 本来就是 `(0,0,0)`，乘任何数都是 0，所以看着完全正常
→ 外星人走各自的 BodyDef，AI 翻译没有对应译文条目，所以不受影响

它同时还改坏了 20 多种非字符串字段（`SoundContext` 248 次 / `DesignationCategoryDef` 54 次 /
`RoyalTitleDef` 52 次 / `FoodTypeFlags` 32 次，连 `System.Boolean` 都改了 22 次）。
`bodyPartOf` 只是被它改坏的其中一个。

---

## 修法

在 SA 计算部位偏移**之前**，按 `BodyAddons` 的**固定索引**（0~9）把
`bodyPartName` / `defaultHediffName` / `customPath` / `bodyPartOf` / `isBreast`
恢复成 `_HumanBody.xml` 里的原值，并在 `bone` 为 null 时补回骨骼绑定。

**用索引而不是名字**：名字本身可能已经被翻译成中文，不能作为判据。
五个体型（Female / Thin / Male / Hulk / Fat）的部位顺序完全一致，所以索引稳定。

### 原值表（来自 `_HumanBody.xml`，五个体型完全相同）

| idx | partName | boneName | hediff | bodyPartOf | customPath |
|---|---|---|---|---|---|
| 0 | Breasts | Breasts | Breasts | Breasts | — |
| 1 | Nipples | Breasts | Breasts | Breasts | — |
| 2 | Breasts2 | Breasts2 | Breasts | Breasts | Breasts |
| 3 | Nipples2 | Breasts2 | Breasts | Breasts | Nipples |
| 4 | Vagina | Vagina | Vagina | Vagina | — |
| 5 | Anus | Anus | Anus | Anus | — |
| 6 | Belly | Belly | BellyBulge | Belly | — |
| 7 | Penis | Penis | Penis | Penis | — |
| 8 | Balls | Balls | Penis | Balls | Penis/Balls |
| 9 | PubicHair | PubicHair | Default | PubicHair | — |

### 为什么不用另外那几种改法

| 方案 | 为什么不用 |
|---|---|
| 关掉 AI 翻译的「翻译 Def 字段」 | 用户明确否掉 —— 开发者控制台就看不懂了，找工具受影响 |
| Hook SA 的字段解析 | 1.7 的 Waylith 把 `HarmonyLib` 内嵌进 `Assembly-CSharp.dll` 且标为 internal，第三方模组无法 `using HarmonyLib` 编译 |
| 删掉 AI 翻译的缓存条目 | 无效 —— 它是运行时从云端拉译文，不落盘 |
| 存档迁移 | 不适用 —— 用人物编辑器重新生成的角色同样复现 |

所以只能走「定期校正 + 反射」这条路。渲染是每帧，校正每 60 tick 一次，足够让后续渲染用上正确值。

---

## 自动让路（三条，任一成立就什么都不做）

1. 找不到 SA 的 `ApparelRecorderComp` → 该 pawn 直接跳过
2. 找不到 `SizedApparelBodyPart` 或字段改名 → 反射返回 null → 记一条日志后跳过
3. 非智人（`defName != "Human"`）→ 一律不碰，外星人零影响

另外：AI 翻译被关掉时字段本来就是对的，逐字段比较会发现「无需修改」→ 零写入。

---

## 构建

```powershell
cd Source
dotnet build -c Release
# 产物：bin\Release\GNHSABodyPartFix.dll
# 部署：复制到 1.6\Assemblies\ 与 1.7\Assemblies\ 各一份
```

`TargetFramework` 是 **net48** —— 1.6 跑 Mono、1.7 跑 CoreCLR，net48 是唯一
「一份 dll 两个版本通用」的目标框架。本仓库其余 12 个 csproj 也都是 net48 / net472。

---

## 排查记录

这个问题用户报了很久，前前后后否掉了十几个猜测：Gonadz 尺寸冲突、某个身形模组的
层偏移补丁、软体物理模组、存档迁移残留、贴图被覆盖、新增体型让骨骼组对不上……全都不是。

最后是在 1,198 个模组里做二分：从加载顺序末尾往前一段段移除，**七轮从 1198 缩到 1**，
才锁定 AI 翻译。每一轮都是「配置零错误 + 只看私处画不画」，所以不会误判。

| 轮 | 移除范围 | 数量 | 结果 |
|---|---|---:|---|
| 1 | 末尾 1~100 | 100 | ✅ 正常 |
| 2 | 末尾 1~50 | 50 | ✅ 正常 |
| 3 | 末尾 1~25 | 25 | ✅ 正常 |
| 4 | 末尾 1~12 | 12 | ❌ 坏 → 不在 1~12 |
| 5 | 末尾 13~25 | 13 | ✅ 正常 → 在 13~25 |
| 6 | 末尾 13~18 | 6 | ❌ 坏 → 不在 13~18 |
| 7 | **只关 AI 翻译** | **1** | **✅ 正常 → 锁死** |

根因确认后写这个补丁，第一次就通了。

---

## 许可

本模组代码由人类作者设计、审阅与实机验证；撰写过程有 AI 助手辅助。
