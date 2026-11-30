/* ════════════════════════════════════════════════════════════════════
 *  RTAIPlayer.cs — EX 模式黑方 AI（人机）
 *
 *  ★2026-11-28 按新架构重写：旧版（_backup_20261121/RTAIPlayer.cs）依赖
 *  旧控制器的 g.Units / g.ExecuteMove / g.AIProduceGuard 等接口，已废弃。
 *  本版直接对接 RTGameController（2026-11-21 重写版）暴露的钩子：
 *    读：TypeCdRemaining / PieceCdRemaining / BlackRes / CurrentPhase /
 *        LastRedActionTime / BlackCardCdRemaining / BlackMajorLeft
 *    写：ExecuteAIMove（走子：扣军饷/走子CD/护驾/动画/结算，与玩家同路径）
 *        AIDeployAt   （部署：卡槽CD/限产/半场校验，与红方同规则）
 *
 *  决策方式（与回合制 AI 的区别：实时、轻量、每 tick 一步）：
 *  1. 每 interval 秒决策一次：枚举黑方全部可动棋子（同类CD好 + 部署CD好 +
 *     军饷够）的全部合法落点（RTMoveGen.Targets，EX 规则：无送将预检、
 *     吃将即胜），逐个在 RTUnit 快照上"模拟 → 打分 → 撤销"，不碰 ChessArray。
 *  2. 打分 = StaticEval（材料 + 兵推进 + 护驾储备 + 主力过河）
 *           − threatWeight × BestEnemyCapture（红方下一步白吃的最大价值）；
 *     吃无护驾的红帅 = 材料分直接 +10000（必胜路径自然排到第一）；
 *     吃有护驾的红帅 = 按护驾规则（2026-11-30 同归于尽版）模拟为
 *     "最近的仕与来犯者一起阵亡"，与 RTGameController 的实际行为一致。
 *  3. ★基本盘：走完后黑将无活仕护驾且红方一步可达 → 一票否决。EX 允许
 *     弃将，但把将白送给对面不属于"低难度"，属于 BUG，所以四个难度都过滤；
 *     全部候选都送将时才保留原候选（已是必死局）。
 *  4. 难度 = 决策间隔 + 随机度 + 威胁权重 + 部署概率（取开始界面写入的
 *     PlayerPrefs.Difficulty）：
 *       Easy:    6.0s，90% 走随机次优步，不看威胁，不部署
 *       Normal:  5.0s，静态最优 + 10% 随机，15% 概率部署
 *       Hard:    4.2s，威胁惩罚 + 5% 随机，35% 概率部署
 *       Lunatic: 3.6s，更高威胁权重、零随机、50% 概率部署
 *  5. 部署（黑方也吃 EX 资源规则）：与红方一致——阶段 1~3 可部署、入口
 *     门槛 RedeployCost、实际扣 CostOf、卡槽 CD 用 CardDeployCd
 *     （2026-11-30 起车/马/炮不限产）；优先补仕（活仕 < 2）→ 车马炮 → 象/卒；
 *     落点按棋子类型偏好（仕→九宫、卒→前沿、车马炮→腹地、象→黑半场）。
 *
 *  节奏控制（RTConfig）：AI 全局行动冷却 AiActionCd（3s）+
 *  玩家行动后 AiResponseDelay（2s）观察期，避免"刚走完就被秒回"。
 * ════════════════════════════════════════════════════════════════════ */
using System.Collections.Generic;
using UnityEngine;

public class RTAIPlayer
{
    private readonly RTGameController g;
    private readonly string difficulty;

    private float interval;        // 决策间隔（秒）
    private float randomness;      // 0~1，越大越爱走次优步
    private float threatWeight;    // 对手吃子威胁的惩罚权重
    private float deployChance;    // 每次部署试探（每 2 秒一次）的出手概率
    private float nextThink;
    private float nextDeployTry;
    private float lastActionTime = -99f;

    public RTAIPlayer(RTGameController game, string diff)
    {
        g = game;
        difficulty = diff;
        switch (diff)
        {
            case "Easy":
                interval = 6.0f; randomness = 0.9f; threatWeight = 0f; deployChance = 0f;
                break;
            case "Hard":
                interval = 4.2f; randomness = 0.05f; threatWeight = 0.7f; deployChance = 0.35f;
                break;
            case "Lunatic":
                interval = 3.6f; randomness = 0f; threatWeight = 0.85f; deployChance = 0.5f;
                break;
            default:   // Normal（含未知值兜底）
                interval = 5.0f; randomness = 0.1f; threatWeight = 0f; deployChance = 0.15f;
                break;
        }
        nextThink = Time.time + 4f;   // 开局给玩家几秒观察时间
        Debug.Log($"[RT][AI] 黑方 AI 就绪（难度 {difficulty}，决策间隔 {interval}s）");
    }

    /// <summary>每帧由 RTGameController.Update 调用（暂停时控制器被禁用，AI 自动停）。</summary>
    public void Tick()
    {
        float now = Time.time;
        if (g.GameOver || g.AllowMove) return;

        // 部署试探：每 2 秒最多一次，按难度概率出手（Easy 不部署）
        if (deployChance > 0f && now >= nextDeployTry)
        {
            nextDeployTry = now + 2f;
            if (Random.value < deployChance && TryDeploy())
            {
                lastActionTime = now;
                return;
            }
        }

        if (now < nextThink) return;
        if (now - lastActionTime < RTConfig.AiActionCd) return;           // AI 全局行动冷却
        if (now - g.LastRedActionTime < RTConfig.AiResponseDelay) return; // 玩家刚行动完，留观察期

        nextThink = now + interval;
        if (TryMove()) lastActionTime = now;
    }

    // ════════════════════════════════════════════════════════════════
    //  走子决策：枚举候选 → 模拟打分 → 送将过滤 → 随机扰动 → 执行
    // ════════════════════════════════════════════════════════════════

    private bool TryMove()
    {
        // 从 ChessArray 拍快照（含部署出来的新子），模拟只在快照上做
        List<RTUnit> units = RTMoveGen.FromChessArray();
        List<Candidate> cands = new List<Candidate>();

        foreach (RTUnit u in units)
        {
            if (u.Dead || u.IsRed) continue;
            if (g.TypeCdRemaining(false, u.Type) > 0f) continue;   // 走子 CD（同类每方共用）
            if (g.PieceCdRemaining(u.Id) > 0f) continue;           // 部署 CD 中的新子还不能动
            if (RTConfig.CostOf(u.Type) > g.BlackRes) continue;    // 军饷不够

            foreach (Vector2Int t in RTMoveGen.Targets(units, u))
                cands.Add(new Candidate { unit = u, tx = t.x, ty = t.y, victimId = -1 });
        }

        if (cands.Count == 0) return false;

        foreach (Candidate c in cands)
            c.score = ScoreMove(units, c);

        // ★基本盘：走完后黑将无护驾且红方一步可达 → 一票否决（所有难度）。
        //   全部候选都送将 → 已是必死局，保留原候选。
        List<Candidate> safe = new List<Candidate>();
        foreach (Candidate c in cands)
            if (!c.givesKing) safe.Add(c);
        if (safe.Count > 0) cands = safe;

        cands.Sort((a, b) => b.score.CompareTo(a.score));

        Candidate pick = cands[0];
        if (cands.Count > 1 && Random.value < randomness)
            pick = cands[Random.Range(0, Mathf.Min(cands.Count, 4))];

        return g.ExecuteAIMove(pick.unit.Id, pick.victimId, pick.tx, pick.ty);
    }

    /// <summary>
    /// 单个候选走法的打分：模拟 → StaticEval − 威胁惩罚 → 撤销。
    /// 顺带记录 victimId（以快照为准）与 givesKing（送将标志）。
    /// </summary>
    private float ScoreMove(List<RTUnit> units, Candidate c)
    {
        RTUnit victim = RTMoveGen.At(units, c.tx, c.ty);
        c.victimId = victim != null ? victim.Id : -1;

        int ox = c.unit.X, oy = c.unit.Y;
        bool victimWasDead = victim != null && victim.Dead;

        // ★2026-11-30 规则：护驾同归于尽——吃将时守方有活仕 →
        //   最近的仕与来犯者一起阵亡、将帅存活（模拟与控制器行为一致）。
        if (victim != null && victim.Type == ChessManager.Chess.ChessType.帅)
        {
            RTUnit guard = NearestLiveAdvisor(units, true, victim);
            if (guard != null)
            {
                bool guardWasDead = guard.Dead;
                bool unitWasDead = c.unit.Dead;
                guard.Dead = true;
                c.unit.Dead = true;
                float guardScore = StaticEval(units) - threatWeight * BestEnemyCapture(units);
                c.givesKing = KingHanging(units);   // 双亡后黑将是否仍暴露
                guard.Dead = guardWasDead;
                c.unit.Dead = unitWasDead;
                return guardScore;
            }
        }

        // 普通走子/吃子：模拟 → 打分 → 撤销
        c.unit.X = c.tx; c.unit.Y = c.ty;
        if (victim != null) victim.Dead = true;

        c.givesKing = KingHanging(units);
        float score = StaticEval(units) - threatWeight * BestEnemyCapture(units);
        if (c.givesKing) score -= 5000f;   // 送将重罚（未被一票否决兜住时也压排序）

        if (victim != null) victim.Dead = victimWasDead;
        c.unit.X = ox; c.unit.Y = oy;
        return score;
    }

    // ════════════════════════════════════════════════════════════════
    //  部署决策：优先补仕 → 车马炮 → 象/卒；落点按类型偏好随机
    // ════════════════════════════════════════════════════════════════

    /// <summary>
    /// 黑方 AI 部署（与红方卡槽规则一致：阶段 1~3、入口门槛 RedeployCost、
    /// 实际扣 CostOf、车马炮共享限产、卡槽 CD 同 CardDeployCd）。
    /// </summary>
    private bool TryDeploy()
    {
        int phase = g.CurrentPhase;
        if (phase < 1 || phase > 3) return false;
        if (g.BlackRes < RTConfig.RedeployCost) return false;

        List<RTUnit> units = RTMoveGen.FromChessArray();

        bool needAdvisor = CountType(units, ChessManager.Chess.ChessType.士, false) < 2;
        int[] priority = needAdvisor
            ? new[] { 4, 0, 1, 2, 3, 5 }        // 士 车 马 炮 象 卒
            : new[] { 0, 1, 2, 3, 5 };          // 车 马 炮 象 卒

        foreach (int card in priority)
        {
            if (g.BlackCardCdRemaining(card) > 0f) continue;
            ChessManager.Chess.ChessType type = RTUI.CardTypes[card];
            bool isMajor = type == ChessManager.Chess.ChessType.车 ||
                           type == ChessManager.Chess.ChessType.马 ||
                           type == ChessManager.Chess.ChessType.炮;   // 仅用于日志/优先级，不限产（2026-11-30）
            if (RTConfig.CostOf(type) > g.BlackRes) continue;

            Vector2Int sq = PickDeploySquare(units, type);
            if (sq.x < 0) continue;
            if (g.AIDeployAt(card, sq.x, sq.y))
            {
                Debug.Log($"[RT][AI] 黑方部署 {type} → ({sq.x},{sq.y})");
                return true;
            }
        }
        return false;
    }

    private int CountType(List<RTUnit> units, ChessManager.Chess.ChessType type, bool red)
    {
        int n = 0;
        foreach (RTUnit u in units)
            if (!u.Dead && u.IsRed == red && u.Type == type) n++;
        return n;
    }

    /// <summary>
    /// 按棋子类型选部署落点（黑半场 行5~9）：
    /// 仕→九宫(行7~9,列3~5)；卒→前沿(行5~6)；车马炮→腹地(行5~7)；象→黑半场；
    /// 首选区满格时退化为整个黑半场；全满返回 (-1,-1)。
    /// </summary>
    private Vector2Int PickDeploySquare(List<RTUnit> units, ChessManager.Chess.ChessType type)
    {
        int y0, y1;
        switch (type)
        {
            case ChessManager.Chess.ChessType.士: y0 = 7; y1 = 9; break;
            case ChessManager.Chess.ChessType.卒: y0 = 5; y1 = 6; break;
            case ChessManager.Chess.ChessType.象: y0 = 5; y1 = 9; break;
            default:                              y0 = 5; y1 = 7; break;   // 车马炮
        }

        List<Vector2Int> zone = CollectEmptySquares(units, type, y0, y1);
        if (zone.Count == 0) zone = CollectEmptySquares(units, type, 5, 9);   // 兜底：整个黑半场
        if (zone.Count == 0) return new Vector2Int(-1, -1);
        return zone[Random.Range(0, zone.Count)];
    }

    private List<Vector2Int> CollectEmptySquares(List<RTUnit> units, ChessManager.Chess.ChessType type, int y0, int y1)
    {
        List<Vector2Int> res = new List<Vector2Int>();
        for (int y = y0; y <= y1; y++)
            for (int x = 0; x <= 8; x++)
            {
                if (type == ChessManager.Chess.ChessType.士 && (x < 3 || x > 5)) continue;
                if (RTMoveGen.At(units, x, y) == null) res.Add(new Vector2Int(x, y));
            }
        return res;
    }

    // ════════════════════════════════════════════════════════════════
    //  评估辅助（全部在 RTUnit 快照上做，不碰 ChessArray）
    // ════════════════════════════════════════════════════════════════

    /// <summary>黑方视角静态评估：材料 + 兵推进 + 护驾储备 + 过河主力加成。</summary>
    private float StaticEval(List<RTUnit> units)
    {
        float s = 0f;
        foreach (RTUnit u in units)
        {
            if (u.Dead) continue;
            float v = RTConfig.ValueOf(u.Type);   // 生产的仕按士计价（卫已并入仕）
            float sign = u.IsRed ? -1f : 1f;
            s += sign * v;

            if (u.Type == ChessManager.Chess.ChessType.卒 && !u.IsRed && u.Y < 6)
                s += (6 - u.Y) * 8f;              // 黑卒推进（y 越小越深入红方阵地）
            if (u.Type == ChessManager.Chess.ChessType.卒 && u.IsRed && u.Y > 3)
                s -= (u.Y - 3) * 8f;              // 红兵推进（威胁黑方）
            if (!u.IsRed && (u.Type == ChessManager.Chess.ChessType.车 ||
                             u.Type == ChessManager.Chess.ChessType.炮) && u.Y <= 4)
                s += 15f;                         // 黑方主力过河压制
            if (u.Type == ChessManager.Chess.ChessType.士)
                s += sign * 60f;                  // 护驾储备价值
        }
        return s;
    }

    /// <summary>模拟局面中红方下一步能吃到的最大价值（不考虑红方 CD/军饷，按最坏情况估计）。</summary>
    private float BestEnemyCapture(List<RTUnit> units)
    {
        float best = 0f;
        foreach (RTUnit u in units)
        {
            if (u.Dead || !u.IsRed) continue;
            foreach (Vector2Int t in RTMoveGen.Targets(units, u))
            {
                RTUnit victim = RTMoveGen.At(units, t.x, t.y);
                if (victim == null) continue;
                float v = RTConfig.ValueOf(victim.Type);
                if (v > best) best = v;
            }
        }
        return best;
    }

    /// <summary>黑将当前是否"无活仕护驾且红方一步可达"（会被白吃将直接输）。</summary>
    private bool KingHanging(List<RTUnit> units)
    {
        RTUnit king = null;
        foreach (RTUnit u in units)
            if (!u.Dead && !u.IsRed && u.Type == ChessManager.Chess.ChessType.帅) { king = u; break; }
        if (king == null) return false;   // 将已没了 = 对局已结束

        foreach (RTUnit u in units)
            if (!u.Dead && !u.IsRed && u.Type == ChessManager.Chess.ChessType.士) return false; // 有活仕护驾

        foreach (RTUnit u in units)
        {
            if (u.Dead || !u.IsRed) continue;
            foreach (Vector2Int t in RTMoveGen.Targets(units, u))
                if (t.x == king.X && t.y == king.Y) return true;
        }
        return false;
    }

    /// <summary>离将帅曼哈顿距离最近的活仕（同距取小 Id，与控制器 FindNearestLiveAdvisor 一致）。</summary>
    private RTUnit NearestLiveAdvisor(List<RTUnit> units, bool defenderRed, RTUnit king)
    {
        RTUnit best = null;
        int bestDist = int.MaxValue;
        foreach (RTUnit u in units)
        {
            if (u.Dead || u.IsRed != defenderRed || u.Type != ChessManager.Chess.ChessType.士) continue;
            int d = Mathf.Abs(u.X - king.X) + Mathf.Abs(u.Y - king.Y);
            if (d < bestDist || (d == bestDist && best != null && u.Id < best.Id))
            {
                bestDist = d;
                best = u;
            }
        }
        return best;
    }

    private class Candidate
    {
        public RTUnit unit;
        public int tx, ty;
        public int victimId;
        public bool givesKing;
        public float score;
    }
}
