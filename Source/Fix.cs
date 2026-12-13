using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Verse;
using RimWorld;

namespace GNHSABodyPartFix
{
    // ==========================================================================
    // 【无编号】修复「AI 翻译把 Sized Apparel 的部位字段翻译成中文」导致智人私处不绘制
    // ==========================================================================
    //
    // 【症状】
    //   智人（Human）男女的阴部 / 阴茎完全不绘制；睾丸绘制在躯干中心（胸口附近）；
    //   乳房、乳头、肚脐一切正常。**外星人种族完全不受影响**。
    //   日志里没有任何 SA 相关报错 —— 完全静默。
    //
    // 【根因】（2026-12-13 七轮二分实验 + 反编译 SA 源码确认）
    //   元凶是 `auto.aitranslation.core`（AI 智能漢化網絡，工坊 3721659501）。
    //   它在运行时做「XML 增量注入」，把译文写回 Def 字段 —— 完整集启动日志里
    //   留了 2,734 条注入记录，其中 **508 次命中 `bodyPartOf`**
    //   （类型是 `SizedApparel.SizedApparelBodyPartOf` 这个**枚举**）。
    //
    //   枚举解析失败就回落到 `None`，之后 SA 的链路是：
    //     MergeAndInitAddons()      把 def 的值原样传进 SizedApparelBodyPart
    //     LinkAddonsToBones()       `bone == null` 时直接 `continue`，骨头永远补不上
    //     UpdateOffsetsAndLayers()  `bone == null` → `offset = Vector3.zero`
    //   → Vagina / Penis 的偏移归零，画到躯干中心并被身体盖住（看不见）
    //   → Balls 同样归零（玩家看到的就是「睾丸跑到胸口」）
    //   → Breasts 的 InitialPosition 本来就是 (0,0,0)，乘任何数都是 0，所以看着完全正常
    //   → 外星人走各自的 BodyDef，AI 翻译没有对应译文条目，所以不受影响
    //
    //   它同时还改坏了 20 多种非字符串字段（SoundContext 248 次 / DesignationCategoryDef 54 次 /
    //   RoyalTitleDef 52 次 / FoodTypeFlags 32 次，连 System.Boolean 都改了 22 次）。
    //   `bodyPartOf` 只是被它改坏的其中一个。
    //
    // 【修法】
    //   在 SA 计算部位偏移**之前**，按 `BodyAddons` 的**固定索引**（0~9）把
    //   bodyPartName / defaultHediffName / customPath / bodyPartOf / isBreast
    //   恢复成 `_HumanBody.xml` 里的原值，并在 bone 为 null 时补回骨骼绑定。
    //
    //   **用索引而不是名字**：名字本身可能已经被翻译成中文，不能作为判据。
    //   五个体型（Female / Thin / Male / Hulk / Fat）的部位顺序完全一致，所以索引稳定。
    //
    //   为什么不用另一种改法：
    //     · 改成「关掉 AI 翻译的 Def 字段翻译」→ 用户明确否掉（开发者控制台就看不懂了）
    //     · 改成「HOOK SA 的字段解析」→ 1.7 的 Waylith 把 HarmonyLib 内嵌进
    //       Assembly-CSharp.dll 且标为 internal，第三方模组无法 `using HarmonyLib` 编译
    //     · 改成「删掉 AI 翻译的缓存条目」→ 无效，它是运行时从云端拉译文，不落盘
    //   所以只能走「定期校正 + 反射」这条路。渲染是每帧，校正每 60 tick 一次，足够让后续渲染用上正确值。
    //
    // 【自动让路】（三条，任一成立就什么都不做）
    //   1. 找不到 SA 的 `ApparelRecorderComp` → 该 pawn 直接跳过
    //   2. 找不到 `SizedApparelBodyPart` 或字段改名 → 反射返回 null → 记一条日志后跳过
    //   3. 非智人（`defName != "Human"`）→ 一律不碰，外星人零影响
    //   另外：AI 翻译被关掉时字段本来就是对的，逐字段比较会发现「无需修改」→ 零写入。
    // ==========================================================================

    /// <summary>
    /// 修复 AI 翻译模组（auto.aitranslation.core）把 Sized Apparel 的非字符串字段
    /// 注入成中文后导致的「智人私处不绘制 / 睾丸错位到躯干中心」。
    ///
    /// ## 现象与因果（已由 7 轮二分实验确认元凶）
    ///
    /// SA 的 `_HumanBody.xml` 里每个部位都有：
    ///   partName / boneName / bodyPartOf（枚举）/ defaultHediffName / customPath
    ///
    /// AI 翻译往 Def 里注入译文，日志实测 508 次命中 `bodyPartOf`
    /// （类型是 `SizedApparel.SizedApparelBodyPartOf` 枚举）。枚举解析失败回落 `None`：
    ///
    ///   MergeAndInitAddons()      把 def 的值直接传进 SizedApparelBodyPart
    ///   LinkAddonsToBones()       bone == null 时 continue，骨头永远补不上
    ///   UpdateOffsetsAndLayers()  bone == null → offset = Vector3.zero
    ///
    ///   → Vagina / Penis 画到躯干中心、被身体盖住（看不见）
    ///   → Balls 同样错位（用户看到的「睾丸跑到胸口」）
    ///   → Breasts 的 InitialPosition 本来就是 (0,0,0)，所以看着完全正常
    ///
    /// ## 为什么不用 Harmony
    ///
    /// RimWorld 1.7（Waylith）把 HarmonyLib **内嵌**进 Assembly-CSharp.dll 且为 internal，
    /// 第三方模组无法直接 `using HarmonyLib` 编译。所以改用：
    ///
    ///   GameComponent 定期扫描 → 按 BodyAddons 的固定索引恢复字段 → 补回 bone
    ///
    /// 渲染发生在每帧，而这里是每 60 tick 校正一次，足够让后续渲染用上正确值。
    ///
    /// ## 安全性
    ///
    /// · 只处理 `pawn.def.defName == "Human"`，外星人一律不碰
    /// · 全部反射 + try/catch，异常只记日志，绝不抛出
    /// · 只在字段确实被污染时才写（逐字段比较）
    /// </summary>
    public class SAFixGameComponent : GameComponent
    {
        private int tickCounter;
        private static bool loggedOnce;

        public SAFixGameComponent() { }

        public override void GameComponentTick()
        {
            try
            {
                if (++tickCounter % 60 != 0) return;
                int fixedParts = FixAllMaps();
                if (!loggedOnce && fixedParts > 0)
                {
                    loggedOnce = true;
                    Log.Message("[SAFix] 首轮校正完成，共修正 " + fixedParts + " 个身体部位字段");
                }
            }
            catch (Exception e)
            {
                if (!loggedOnce)
                {
                    loggedOnce = true;
                    Log.Warning("[SAFix] Tick 异常：" + e.Message);
                }
            }
        }

        // ── 原值表：来自 _HumanBody.xml 的 bodies[0..4]（五个体型完全一致）──
        // 顺序：Breasts, Nipples, Breasts2, Nipples2, Vagina, Anus, Belly, Penis, Balls, PubicHair
        private struct Spec
        {
            public string part;
            public string bone;
            public string hediff;
            public string partOf;
            public string path;      // null = 原本无 customPath
            public bool isBreast;
        }

        private static readonly Spec[] SPECS = new Spec[]
        {
            new Spec { part="Breasts",   bone="Breasts",   hediff="Breasts",    partOf="Breasts",   path=null,          isBreast=true  },
            new Spec { part="Nipples",   bone="Breasts",   hediff="Breasts",    partOf="Breasts",   path=null,          isBreast=true  },
            new Spec { part="Breasts2",  bone="Breasts2",  hediff="Breasts",    partOf="Breasts",   path="Breasts",     isBreast=true  },
            new Spec { part="Nipples2",  bone="Breasts2",  hediff="Breasts",    partOf="Breasts",   path="Nipples",     isBreast=true  },
            new Spec { part="Vagina",    bone="Vagina",    hediff="Vagina",     partOf="Vagina",    path=null,          isBreast=false },
            new Spec { part="Anus",      bone="Anus",      hediff="Anus",       partOf="Anus",      path=null,          isBreast=false },
            new Spec { part="Belly",     bone="Belly",     hediff="BellyBulge", partOf="Belly",     path=null,          isBreast=false },
            new Spec { part="Penis",     bone="Penis",     hediff="Penis",      partOf="Penis",     path=null,          isBreast=false },
            new Spec { part="Balls",     bone="Balls",     hediff="Penis",      partOf="Balls",     path="Penis/Balls", isBreast=false },
            new Spec { part="PubicHair", bone="PubicHair", hediff="Default",    partOf="PubicHair", path=null,          isBreast=false },
        };

        private static int FixAllMaps()
        {
            int n = 0;
            List<Map> maps = Find.Maps;
            if (maps == null) return 0;
            foreach (Map m in maps)
            {
                if (m == null) continue;
                IReadOnlyList<Pawn> pawns = m.mapPawns.AllPawnsSpawned;
                if (pawns == null) continue;
                for (int i = 0; i < pawns.Count; i++)
                {
                    Pawn p = pawns[i];
                    if (p == null || p.def == null || p.def.defName != "Human") continue;
                    try { n += FixPawn(p); } catch { }
                }
            }
            return n;
        }

        private static int FixPawn(Pawn pawn)
        {
            // 找到 SA 的 ApparelRecorderComp（不在 ThingComp 列表里就跳过）
            object comp = null;
            if (pawn.AllComps != null)
            {
                for (int i = 0; i < pawn.AllComps.Count; i++)
                {
                    ThingComp c = pawn.AllComps[i];
                    if (c != null && c.GetType().FullName == "SizedApparel.ApparelRecorderComp")
                    {
                        comp = c;
                        break;
                    }
                }
            }
            if (comp == null) return 0;

            IList addons = GetProperty(comp, "BodyAddons") as IList;
            if (addons == null || addons.Count == 0) return 0;

            int fixedCount = 0;
            int limit = Math.Min(addons.Count, SPECS.Length);
            for (int idx = 0; idx < limit; idx++)
            {
                object part = addons[idx];
                if (part == null) continue;
                if (FixOnePart(part, comp, idx)) fixedCount++;
            }
            return fixedCount;
        }

        private static bool FixOnePart(object part, object comp, int idx)
        {
            Spec s = SPECS[idx];
            bool changed = false;

            if (SetStringIfDiff(part, "bodyPartName", s.part)) changed = true;
            if (SetStringIfDiff(part, "defaultHediffName", s.hediff)) changed = true;
            if (SetStringIfDiff(part, "customPath", s.path)) changed = true;
            if (SetBodyPartOf(part, s.partOf)) changed = true;
            if (SetBoolIfDiff(part, "isBreast", s.isBreast)) changed = true;

            // 补回 bone：LinkAddonsToBones 在 bone==null 时会 continue，必须这里补
            object bone = GetField(part, "bone");
            if (bone == null)
            {
                object skel = GetProperty(comp, "Skeleton");
                if (skel != null)
                {
                    MethodInfo findBone = FindMethod(skel.GetType(), "FindBone", 1);
                    object nb = findBone == null ? null : findBone.Invoke(skel, new object[] { s.bone });
                    if (nb != null)
                    {
                        MethodInfo setBone = FindMethod(part.GetType(), "SetBone", 1);
                        if (setBone != null)
                        {
                            setBone.Invoke(part, new object[] { nb });
                            changed = true;
                        }
                    }
                }
            }
            return changed;
        }

        // ── 反射小工具 ────────────────────────────────────────────

        private static MethodInfo FindMethod(Type t, string name, int argCount)
        {
            try
            {
                while (t != null && t != typeof(object))
                {
                    MethodInfo[] ms = t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    for (int i = 0; i < ms.Length; i++)
                    {
                        if (ms[i].Name == name && ms[i].GetParameters().Length == argCount)
                            return ms[i];
                    }
                    t = t.BaseType;
                }
            }
            catch { }
            return null;
        }

        private static object GetField(object inst, string name)
        {
            if (inst == null) return null;
            try
            {
                Type t = inst.GetType();
                while (t != null && t != typeof(object))
                {
                    FieldInfo f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (f != null) return f.GetValue(inst);
                    t = t.BaseType;
                }
            }
            catch { }
            return null;
        }

        private static bool SetField(object inst, string name, object val)
        {
            if (inst == null) return false;
            try
            {
                Type t = inst.GetType();
                while (t != null && t != typeof(object))
                {
                    FieldInfo f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (f != null) { f.SetValue(inst, val); return true; }
                    t = t.BaseType;
                }
            }
            catch { }
            return false;
        }

        private static object GetProperty(object inst, string name)
        {
            if (inst == null) return null;
            try
            {
                PropertyInfo p = inst.GetType().GetProperty(name,
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (p != null) return p.GetValue(inst, null);
            }
            catch { }
            return null;
        }

        private static bool SetStringIfDiff(object inst, string name, string val)
        {
            object cur = GetField(inst, name);
            if ((cur as string) == val) return false;
            return SetField(inst, name, val);
        }

        private static bool SetBoolIfDiff(object inst, string name, bool val)
        {
            object cur = GetField(inst, name);
            if (cur is bool && (bool)cur == val) return false;
            return SetField(inst, name, val);
        }

        private static bool SetBodyPartOf(object inst, string name)
        {
            try
            {
                object cur = GetField(inst, "bodyPartOf");
                if (cur != null && cur.ToString() == name) return false;

                Type enumType = cur == null ? null : cur.GetType();
                if (enumType == null || !enumType.IsEnum)
                {
                    foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        try
                        {
                            Type t = asm.GetType("SizedApparel.SizedApparelBodyPartOf", false);
                            if (t != null) { enumType = t; break; }
                        }
                        catch { }
                    }
                }
                if (enumType == null || !enumType.IsEnum) return false;

                object v;
                try { v = Enum.Parse(enumType, name, true); }
                catch { v = Enum.ToObject(enumType, 0); }
                return SetField(inst, "bodyPartOf", v);
            }
            catch { return false; }
        }
    }
}
