/* ════════════════════════════════════════════════════════════════════
 *  RTConfig.cs — EX 模式（资源实时对战）全部可调数值
 *  来源：_check/新模式_资源实时对战_设计方案.md v2.1
 *  调平衡只改这个文件，不动逻辑代码。
 * ════════════════════════════════════════════════════════════════════ */
public static class RTConfig
{
    // ---------- 军饷 ----------
    // ★2026-11-30：军饷收入改为"按秒入账"（每满一整秒一次性加当秒速率），
    //   不再逐帧累加——单机与联机（按统一时钟推导）天然一致。
    public const float StartResource = 30f;
    public const float ResourceCap = 120f;
    public const float IncomeT0 = 2f;    // 0 ~ 45 秒
    public const float IncomeT1 = 3f;    // 45 秒 ~ 5 分钟
    public const float IncomeT2 = 5f;    // 5 分钟后（加速资源模式）
    public const float CaptureBountyRatio = 0.4f;   // 吃子赏金 = 被吃子走子成本 × 40%

    // ---------- 全局行动节奏 ----------
    /// <summary>
    /// 玩家全局行动冷却：任何一次走子/部署/生产后，1.5 秒内不能再行动。
    /// 即使不同棋子类型 CD 都好了，也不能连续操作。
    /// </summary>
    public const float HumanActionCd = 1.5f;

    /// <summary>
    /// AI 全局行动冷却：AI 每 3 秒最多行动一次（再叠加它自己的思考间隔）。
    /// 比玩家慢，给玩家留出观察和思考时间。
    /// </summary>
    public const float AiActionCd = 3.0f;

    /// <summary>玩家行动后，AI 至少等这么多秒才允许出手，避免“刚走完就被秒回”。</summary>
    public const float AiResponseDelay = 2.0f;

    // ---------- 表现 ----------
    /// <summary>走子动画时长（秒）。逻辑坐标在走子瞬间就更新，动画只影响视觉。</summary>
    public const float MoveAnimTime = 0.15f;

    // ---------- ★2026-12-01 蓝将彩蛋 ----------
    /// <summary>
    /// EX 开局时把黑方"将"换成蓝色皮肤的概率。
    /// ★先设 1.0f（100%）验证效果，确认后改成 0.01f（1%）。
    /// 资源：Assets/Resources/蓝将.png（Sprite）；联机用 EXBegin 的 T0 做种子，双端同结果。
    /// </summary>
    public const float BlueGeneralChance = 1.0f;

    // ---------- 时间阶段（秒） ----------
    // ★2026-11-30：部署解锁提前到 45 秒（原 90 秒）
    public const float T1Start = 45f;     // 重新部署解锁
    public const float T2Start = 300f;    // 5 分钟：加速资源 + 生产仕关闭
    public const float T3Start = 600f;    // 10 分钟：部署 CD 减缓
    public const float T4Start = 900f;    // 15 分钟：部署完全禁止
    public const float TimeLimit = 1200f; // 20 分钟：按材料结算

    // ---------- 部署（重新部署）CD ----------
    public const float DeployCdT1 = 60f;
    public const float DeployCdT2 = 30f;
    public const float DeployCdT3 = 90f;

    // ---------- 重新部署 ----------
    // ★2026-11-30：取消车/马/炮每局限产（原 MajorRedeployLimit=3），只受卡槽CD与军饷约束
    public const float RedeployCost = 35f;
    public const float RedeployMoveCd = 2f;     // 部署后该棋子走子 CD

    // ---------- 生产仕（★2026-11-21 卫并入仕：九宫内花军饷生产一个普通仕） ----------
    public const float GuardCost = 40f;
    public const float GuardProduceCd = 15f;
    public const int FirstGuardId = 32;         // 生产棋子的 id 起点（标准棋子 0-31，生产的仕从 32 开始编号）

    // ---------- 走子成本 / 走子 CD ----------
    // ★2026-11-19 调整：
    //   1) 走子 CD 改为“每类棋子每方共用一个计时”（见 RTGameController.CdKey）
    //   2) 每一种棋子的 CD 全部上调，整体节奏放慢
    public const float CostPawn = 4f;    public const float CdPawn = 2.0f;
    public const float CostAdvisor = 6f; public const float CdAdvisor = 1.0f;   // ★2026-11-30：仕CD大幅缩短（原3.0s）
    public const float CostElephant = 6f; public const float CdElephant = 3.0f; // 象
    public const float CostHorse = 10f;  public const float CdHorse = 4.5f;
    public const float CostCannon = 12f; public const float CdCannon = 5.5f;
    public const float CostRook = 16f;   public const float CdRook = 6.5f;
    public const float CostKing = 25f;   public const float CdKing = 8.0f;

    // 吃子后额外 CD（攻方）
    public const float CaptureExtraCd = 0.8f;
    public const float CaptureExtraCdHeavy = 1.5f;   // 车/炮

    public static float CostOf(ChessManager.Chess.ChessType t)
    {
        switch (t)
        {
            case ChessManager.Chess.ChessType.卒: return CostPawn;
            case ChessManager.Chess.ChessType.士: return CostAdvisor;
            case ChessManager.Chess.ChessType.象: return CostElephant;
            case ChessManager.Chess.ChessType.马: return CostHorse;
            case ChessManager.Chess.ChessType.炮: return CostCannon;
            case ChessManager.Chess.ChessType.车: return CostRook;
            case ChessManager.Chess.ChessType.帅: return CostKing;
        }
        return 0f;
    }

    public static float CdOf(ChessManager.Chess.ChessType t)
    {
        switch (t)
        {
            case ChessManager.Chess.ChessType.卒: return CdPawn;
            case ChessManager.Chess.ChessType.士: return CdAdvisor;
            case ChessManager.Chess.ChessType.象: return CdElephant;
            case ChessManager.Chess.ChessType.马: return CdHorse;
            case ChessManager.Chess.ChessType.炮: return CdCannon;
            case ChessManager.Chess.ChessType.车: return CdRook;
            case ChessManager.Chess.ChessType.帅: return CdKing;
        }
        return 0f;
    }

    /// <summary>基础棋力价值（AI 评估与 20 分钟材料结算共用）。★生产的仕按士计价（卫已并入仕）。</summary>
    public static float ValueOf(ChessManager.Chess.ChessType t)
    {
        switch (t)
        {
            case ChessManager.Chess.ChessType.帅: return 10000f;
            case ChessManager.Chess.ChessType.车: return 900f;
            case ChessManager.Chess.ChessType.炮: return 450f;
            case ChessManager.Chess.ChessType.马: return 400f;
            case ChessManager.Chess.ChessType.象: return 200f;
            case ChessManager.Chess.ChessType.士: return 200f;
            case ChessManager.Chess.ChessType.卒: return 100f;
        }
        return 0f;
    }
}
