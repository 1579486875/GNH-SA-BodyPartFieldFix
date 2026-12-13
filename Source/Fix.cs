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

        public SAFixGameComponent(Game game) : base() { }
        // ⚠ 必须接受 Game 参数：Verse.Game.FillComponents() 用
        //   Activator.CreateInstance(type, this) 创建组件。
        //   第 9 轮误改成无参 → 实机报 MissingMethodException，组件根本没被创建。
        //   注意 base() 是**无参**形式：1.7 的 Verse.GameComponent 基类没有 (Game) 构造。

        /// <summary>诊断用：确认 GameComponentTick 到底有没有被调用。</summary>
        private static bool tickEntered;

        public override void GameComponentTick()
        {
            try
            {
                // ⚠ 无条件日志（只打一次）：区分「tick 没被调用」与「tick 跑了但没修正」
                //   2026-12-14 01:00：上一版因为一条日志都没有，无法判断卡在哪一环。
                if (!tickEntered)
                {
                    tickEntered = true;
                    Log.Message("[SAFix] GameComponentTick 已被调用（第 " + tickCounter + " 次进入）");
                }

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

        // ── Skeleton 骨骼名标准表（来自 _HumanSkeletonDef.xml 的 <Bones> 顺序，5 个体型一致）──
        //    2026-12-14：AI 翻译会把 Bone.name 也翻掉，导致 Skeleton.FindBone 全部失效。
        private static readonly string[] BONE_ORDER = {
            "Vagina", "Breasts", "Breasts2", "Anus", "Penis", "Balls", "Belly", "PubicHair"
        };
        // south.InitialPosition 的 z 分量，**5 个体型各一组**（顺序：Vagina,Breasts,Breasts2,Anus,Penis,Balls,Belly,PubicHair）
        // 2026-12-14 修正：原先只有 Female 一组，导致 Hulk 等体型被判「坐标不匹配」而跳过（实测跳过 7 次）。
        private static readonly float[][] BONE_SOUTH_Z_ALL = new float[][] {
            new float[] { -0.340f, 0f, -0.075f, -0.290f, -0.320f, -0.320f, 0f, -0.301f }, // Female
            new float[] { -0.312f, 0f, -0.075f, -0.260f, -0.300f, -0.300f, 0f, -0.281f }, // Thin
            new float[] { -0.320f, 0f, -0.075f, -0.268f, -0.301f, -0.301f, 0f, -0.275f }, // Male
            new float[] { -0.438f, 0f, -0.116f, -0.383f, -0.428f, -0.428f, 0f, -0.395f }, // Hulk
            new float[] { -0.354f, 0f, -0.075f, -0.297f, -0.344f, -0.344f, 0f, -0.307f }, // Fat
        };
        private static int boneRenameCount;

        /// <summary>
        /// 把 Skeleton 里被翻译改写的骨骼名恢复成英文。
        /// 按 XML 固定顺序索引对应；用 south 坐标的 z 分量交叉校验。
        /// </summary>
        private static void FixSkeletonNames(object comp, Pawn pawn)
        {
            try
            {
                object skel = GetProperty(comp, "Skeleton");
                if (skel == null) return;
                IList list = GetField(skel, "Bones") as IList;
                if (list == null || list.Count == 0) return;

                for (int i = 0; i < list.Count && i < BONE_ORDER.Length; i++)
                {
                    object bone = list[i];
                    if (bone == null) continue;
                    string cur = GetField(bone, "name") as string;
                    string want = BONE_ORDER[i];
                    if (cur == want) continue;

                    bool zOk = true;
                    try
                    {
                        object south = GetField(bone, "south");
                        object ip = south == null ? null : GetField(south, "InitialPosition");
                        object zf = ip == null ? null : GetField(ip, "z");
                        if (zf is float)
                        {
                            float z = (float)zf;
                            zOk = false;
                            // 与 5 个体型中任意一个接近即视为匹配
                            for (int bi = 0; bi < BONE_SOUTH_Z_ALL.Length; bi++)
                            {
                                if (Math.Abs(z - BONE_SOUTH_Z_ALL[bi][i]) < 0.02f) { zOk = true; break; }
                            }
                        }
                    }
                    catch { }

                    if (!zOk)
                    {
                        if (boneRenameCount < 20)
                        {
                            boneRenameCount++;
                            Log.Warning("[SAFix] 骨骼[" + i + "] 名字=" + cur + " 但坐标不匹配，跳过（防改错）");
                        }
                        continue;
                    }

                    SetField(bone, "name", want);
                    if (boneRenameCount < 20)
                    {
                        boneRenameCount++;
                        Log.Message("[SAFix] 骨骼[" + i + "] 名字 " + cur + " -> " + want + " 已修正");
                    }
                }
            }
            catch (Exception e)
            {
                if (boneRenameCount < 3)
                {
                    boneRenameCount++;
                    Log.Warning("[SAFix] FixSkeletonNames 异常：" + e.Message);
                }
            }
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

        private static int diagPawns;
        private static int diagWithComp;
        private static int diagWithAddons;

        /// <summary>诊断用：只打一次，报告扫描链每一环的数字。</summary>
        private static bool diagDone;

        /// <summary>供 GameComponent 与 MapComponent 共用的校正入口。</summary>
        internal static int RunFixPass()
        {
            diagPawns = 0;
            diagWithComp = 0;
            diagWithAddons = 0;
            int fixedParts = FixAllMaps();

            if (!diagDone)
            {
                diagDone = true;
                Log.Message("[SAFix] 扫描链诊断 —— Human pawn " + diagPawns
                            + " ／ 有 ApparelRecorderComp " + diagWithComp
                            + " ／ BodyAddons 非空 " + diagWithAddons
                            + " ／ 本次修正 " + fixedParts + " 处");

                // 逐部位详情：只挑第一个有 addons 的 pawn 打一次
                try { DumpFirstPawnDetail(); }
                catch (Exception e) { Log.Warning("[SAFix] 详情转储失败：" + e.Message); }
            }
            return fixedParts;
        }

        /// <summary>打印第一个 Human pawn 的逐部位：当前值 vs 期望值。</summary>
        private static void DumpFirstPawnDetail()
        {
            foreach (Map m in Find.Maps)
            {
                if (m == null) continue;
                IReadOnlyList<Pawn> ps = m.mapPawns.AllPawnsSpawned;
                if (ps == null) continue;
                for (int i = 0; i < ps.Count; i++)
                {
                    Pawn p = ps[i];
                    if (p == null || p.def == null || p.def.defName != "Human") continue;
                    object comp = null;
                    if (p.AllComps != null)
                    {
                        for (int k = 0; k < p.AllComps.Count; k++)
                        {
                            ThingComp c = p.AllComps[k];
                            if (c != null && c.GetType().Name == "ApparelRecorderComp") { comp = c; break; }
                        }
                    }
                    if (comp == null) continue;
                    IList addons = GetProperty(comp, "BodyAddons") as IList;
                    if (addons == null || addons.Count == 0) continue;

                    Log.Message("[SAFix] 详情 pawn=" + p.LabelShort + " ／ BodyAddons=" + addons.Count);
                    int lim = Math.Min(addons.Count, SPECS.Length);
                    for (int idx = 0; idx < lim; idx++)
                    {
                        object part = addons[idx];
                        if (part == null) continue;
                        string curName = (GetField(part, "bodyPartName") as string) ?? "(null)";
                        object curOf = GetField(part, "bodyPartOf");
                        string curOfS = curOf == null ? "(null)" : curOf.ToString();
                        object bone = GetField(part, "bone");
                        Spec s = SPECS[idx];
                        bool nameOk = curName == s.part;
                        bool ofOk = curOfS == s.partOf;
                        bool boneOk = bone != null;
                        string curHediff = (GetField(part, "defaultHediffName") as string) ?? "(null)";
                        string curPath = (GetField(part, "customPath") as string) ?? "(null)";
                        object curBreast = GetField(part, "isBreast");
                        string curBreastS = curBreast == null ? "(null)" : curBreast.ToString();
                        Log.Message("[SAFix]   [" + idx + "] name=" + curName
                                    + (nameOk ? " OK" : " 期望=" + s.part)
                                    + " ／ partOf=" + curOfS + (ofOk ? " OK" : " 期望=" + s.partOf)
                                    + " ／ bone=" + (boneOk ? "已绑" : "NULL")
                                    + " ／ hediff=" + curHediff
                                    + " ／ path=" + curPath
                                    + " ／ isBreast=" + curBreastS);
                    }
                    return;   // 只打第一个
                }
            }
            Log.Message("[SAFix] 详情：没有找到任何一个「有 BodyAddons 的 Human pawn」");
        }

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
                    // ⚠ 2026-12-13 修正：原来用 FullName == "SizedApparel.ApparelRecorderComp" 精确匹配，
                    //   但 SA 的 dll 里查不到这个完整串 → 命名空间不是我猜的那个 →
                    //   每个 pawn 都被跳过，补丁静默无效。改用 Name 宽松匹配。
                    if (c != null && c.GetType().Name == "ApparelRecorderComp")
                    {
                        comp = c;
                        break;
                    }
                }
            }
            diagPawns++;
            if (comp == null) return 0;
            diagWithComp++;

            // 关键：先把 Skeleton 里被翻译的骨骼名恢复成英文，
            //   否则后面 SetBone(FindBone(...)) 永远拿到 null
            FixSkeletonNames(comp, pawn);

            IList addons = GetProperty(comp, "BodyAddons") as IList;
            if (addons == null || addons.Count == 0) return 0;
            diagWithAddons++;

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
                string why = "";
                object skel = GetProperty(comp, "Skeleton");
                if (skel == null) { why = "Skeleton=null"; }
                else
                {
                    MethodInfo findBone = FindMethod(skel.GetType(), "FindBone", 1);
                    if (findBone == null) { why = "FindBone 方法没找到"; }
                    else
                    {
                        object nb = null;
                        try { nb = findBone.Invoke(skel, new object[] { s.bone }); }
                        catch (Exception ex) { why = "FindBone 抛异常:" + ex.GetType().Name; }
                        if (why.Length == 0)
                        {
                            if (nb == null) { why = "FindBone(\"" + s.bone + "\") 返回 null"; }
                            else
                            {
                                MethodInfo setBone = FindMethod(part.GetType(), "SetBone", 1);
                                if (setBone == null) { why = "SetBone 方法没找到"; }
                                else
                                {
                                    try { setBone.Invoke(part, new object[] { nb }); }
                                    catch (Exception ex) { why = "SetBone 抛异常:" + ex.GetType().Name; }
                                    if (why.Length == 0)
                                    {
                                        object after = GetField(part, "bone");
                                        why = after == null ? "SetBone 调用后 bone 仍 null" : "已绑";
                                        if (after != null) changed = true;
                                    }
                                }
                            }
                        }
                    }
                }
                if (boneDiagCount < 3)
                {
                    boneDiagCount++;
                    Log.Message("[SAFix] BoneFix [" + idx + "]" + s.part + " → " + why);
                }
            }
            return changed;

        }

        private static int boneDiagCount;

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


    /// <summary>
    /// 双保险：地图级组件。
    ///
    /// 为什么加它：GameComponent 那条路实机证明「创建成功但 tick 没产出日志」，
    /// 而 `MapComponentUpdate` 在地图内每帧都被 `Map.MapUpdate()` 调用，
    /// 由 `Map.FillComponents()` 用 `Activator.CreateInstance(type, this)` 自动创建
    /// （同样需要 (Map) 构造）。
    ///
    /// 两个组件共享同一套校正逻辑（Static 方法），任一个跑起来就生效。
    /// 校正本身是「逐字段比对，只有不同才写」，所以重复调用没有副作用。
    /// </summary>
    public class SAFixMapComponent : MapComponent
    {
        private int tickCounter;
        private static bool logged;

        public SAFixMapComponent(Map map) : base(map) { }

        public override void MapComponentUpdate()
        {
            try
            {
                if (!logged)
                {
                    logged = true;
                    Log.Message("[SAFix] MapComponentUpdate 已被调用（地图组件生效）");
                }
                // 每 60 帧校正一次（60fps 下约 1 秒一次），开销可忽略
                if (++tickCounter % 60 != 0) return;
                SAFixGameComponent.RunFixPass();
            }
            catch (Exception e)
            {
                if (!logged)
                {
                    logged = true;
                    Log.Warning("[SAFix] MapComponentUpdate 异常：" + e.Message);
                }
            }
        }
    }
}
