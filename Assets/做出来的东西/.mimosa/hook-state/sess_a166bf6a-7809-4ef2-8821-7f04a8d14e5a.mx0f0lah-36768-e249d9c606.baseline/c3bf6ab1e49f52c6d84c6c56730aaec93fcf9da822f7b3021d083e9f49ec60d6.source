using System.Collections.Generic;

/* ════════════════════════════════════════════════════════════════════
 *  TranspositionTable.cs — ★方案一新增：Zobrist 哈希 + 带 bound 标志的置换表
 *
 *  为什么需要这个文件：
 *  1. 旧实现用“拼字符串”当 key，每个搜索节点都要 new 一个几十字符的字符串，
 *     GC 压力大、速度慢；改成 64 位 Zobrist 哈希后每节点只有 32 次异或。
 *  2. 旧实现只存一个 float，命中即返回。Alpha-Beta 搜索里很多节点的分数
 *     只是“下界/上界”（因为剪枝截断了真实值），直接当精确值复用会导致
 *     搜索拿到错误分数。这里区分 Exact / LowerBound / UpperBound，
 *     只有与当前窗口兼容的分数才会被使用。
 *  3. key 必须包含“走子方”：同一局面轮到红方和轮到黑方是完全不同的节点。
 *     用两个不同的 side key 区分（旧的字符串 key 靠拼接 isMaximizing 实现，
 *     换成哈希后必须显式异或）。
 *
 *  HardAI 和 LunaticAI 共用本文件。
 * ════════════════════════════════════════════════════════════════════ */

/// <summary>置换表条目的分数可信度标志。</summary>
public enum TTFlag : byte
{
    Exact = 0,       // 精确值（窗口未截断）
    LowerBound = 1,  // 下界：真实分数 >= 记录值（发生 beta 截断）
    UpperBound = 2   // 上界：真实分数 <= 记录值（发生 alpha 截断）
}

/// <summary>64 位 Zobrist 哈希表。固定随机种子，保证每次启动一致。</summary>
public static class Zobrist
{
    /// <summary>PieceSquare[棋子ID, 列0-8, 行0-9]。棋子 id 在一局内不变，因此按 id 索引。</summary>
    public static readonly ulong[,,] PieceSquare = new ulong[32, 9, 10];

    /// <summary>走子方 key：同一局面轮到黑走/红走必须是不同的哈希。</summary>
    public static readonly ulong BlackToMove;
    public static readonly ulong RedToMove;

    static Zobrist()
    {
        var rng = new System.Random(0x5EED2026);   // 固定种子
        for (int p = 0; p < 32; p++)
            for (int x = 0; x < 9; x++)
                for (int y = 0; y < 10; y++)
                    PieceSquare[p, x, y] = NextUlong(rng);
        BlackToMove = NextUlong(rng);
        RedToMove = NextUlong(rng);
    }

    /// <summary>计算当前 ChessArray 的哈希。blackToMove=true 表示该节点轮到黑方走。</summary>
    public static ulong ComputeHash(bool blackToMove)
    {
        ulong h = 0;
        var array = ChessManager.ChessArray;
        for (int i = 0; i < array.Length; i++)
        {
            ChessManager.Chess c = array[i];
            if (c == null || c.Is_Dead) continue;

            int x = ToolManager.ChangeToLineX(c.Vec_X);
            int y = ToolManager.ChangeToLineY(c.Vec_Y);
            if (x < 0 || x > 8 || y < 0 || y > 9) continue;

            h ^= PieceSquare[i, x, y];
        }
        h ^= blackToMove ? BlackToMove : RedToMove;
        return h;
    }

    private static ulong NextUlong(System.Random rng)
    {
        // Random.Next() 返回 0..2^31-1，拼两次得到 64 位
        return ((ulong)(uint)rng.Next() << 32) | (uint)rng.Next();
    }
}

/// <summary>
/// 置换表：key=Zobrist 哈希，值=剩余深度+分数+bound 标志。
/// 用法（Minimax 内）：
///   TryProbe(hash, depth, alpha, beta, out score) → 命中且兼容窗口时直接返回 score
///   Store(hash, depth, score, flag)               → 搜索完写回（更深的记录优先保留）
/// </summary>
public class TranspositionTable
{
    private readonly Dictionary<ulong, TTEntry> map = new Dictionary<ulong, TTEntry>(1 << 16);

    private struct TTEntry
    {
        public int Depth;
        public float Score;
        public TTFlag Flag;
    }

    public void Clear() => map.Clear();

    /// <summary>查询。只有记录深度 >= 当前深度、且 bound 与窗口兼容时才算命中。</summary>
    public bool TryProbe(ulong key, int depth, float alpha, float beta, out float score)
    {
        score = 0f;
        if (!map.TryGetValue(key, out TTEntry e) || e.Depth < depth) return false;

        switch (e.Flag)
        {
            case TTFlag.Exact:
                score = e.Score;
                return true;
            case TTFlag.LowerBound when e.Score >= beta:
                score = e.Score;
                return true;
            case TTFlag.UpperBound when e.Score <= alpha:
                score = e.Score;
                return true;
            default:
                return false;
        }
    }

    /// <summary>写入。同 key 时保留搜索深度更深的记录。</summary>
    public void Store(ulong key, int depth, float score, TTFlag flag)
    {
        if (map.TryGetValue(key, out TTEntry e) && e.Depth > depth) return;
        map[key] = new TTEntry { Depth = depth, Score = score, Flag = flag };
    }
}
