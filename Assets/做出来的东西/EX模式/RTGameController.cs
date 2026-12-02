/* ════════════════════════════════════════════════════════════════════
 *  RTGameController.cs — EX 模式主控制器（替换经典 选择象棋）
 *
 *  ★2026-11-21 重写：EX 场景（复制自单人模式场景）不再挂 选择象棋，
 *  由本组件接管全部对局流程。玩家输入部分按 选择象棋 原版流程实现：
 *  射线点击 → 选中/走子/吃子 → 移动动画 → 将帅被吃结算。
 *
 *  与经典 选择象棋 的差异（EX 设计）：
 *  1. 无回合限制：任意时刻可行动；★2026-11-28 人机接入——黑方由 RTAIPlayer
 *     执子（默认开启，Inspector 的 AIEnabled 可关为"自由双控"：红黑都归玩家）；
 *  2. 走法合法性用 RTMoveGen.CheckMoveRules（无送将预检，允许弃将，吃将即胜）；
 *  3. 计时器为"正计时"（基于原版多人倒计时改造）：无滑条，
 *     场景文本对象显示 mm:ss + 当前阶段提示（阶段时间点取自 RTConfig：
 *     45s 部署解锁（2026-11-30 起） / 5min 加速资源 / 10min 部署CD减缓 / 15min 禁止部署 / 20min 材料结算）。
 *
 *  场景接线（EX模式游戏界面.unity，与原选择象棋组件相同的引用）：
 *    选择框 / ChessBoardTransform / WorringSign1 / WorringSign2 —— 原样拷贝；
 *    计时文本 / 阶段文本 —— 场景里新增的两个 TMP 文本（Unity 侧接线）。
 *  死亡检查（ESC 暂停 + 结算）保持启用，通过 RTGameController.AllowMove /
 *  IsAIThinkingState / enabled 与本控制器协作。
 *  旧版资源/部署/护驾/RT AI 的实现备份在 _backup_20261121/（RTAIPlayer.cs）；
 *  ★2026-11-28 RT AI 已按新架构重写加回（EX模式/RTAIPlayer.cs，AI 执黑），
 *  走子/部署与玩家共用同一套规则与表现入口。
 * ════════════════════════════════════════════════════════════════════ */
using System.Collections;
using System.Collections.Generic;
using SocketGameProtocol;
using UnityEngine;

public class RTGameController : MonoBehaviour
{
    public static RTGameController Instance { get; private set; }

    [Header("棋盘与UI引用（与原选择象棋相同的场景接线）")]
    public GameObject 选择框;                // 选择框预制体（黄框）
    public Transform ChessBoardTransform;    // 棋盘 Transform（坐标换算）
    public GameObject WorringSign1;          // 警告UI: 走法非法
    public GameObject WorringSign2;          // 警告UI: 回合非法（自由模式无回合，保留兼容）

    [Header("UI 管理器（EX 场景的 RTUI 组件，代替经典 游戏界面UI）")]
    public RTUI ui;                          // 计时/阶段/难度显示/卡槽 都在 RTUI

    [Header("EX 人机（黑方 AI；难度取开始界面写入的 PlayerPrefs.Difficulty）")]
    public bool AIEnabled = true;            // false = 自由双控模式（玩家同时操控红黑双方）
    private RTAIPlayer aiPlayer;             // 黑方 AI（null = 自由模式）
    private float lastRedActionTime = -99f;  // 玩家最近一次行动时间（AI 出手前要等 AiResponseDelay）
    private readonly float[] blackCardCdUntil = new float[6];   // 黑方 AI 部署卡槽 CD（与红方同节奏）

    // ★EX 联机（2026-11-30 多人实时对战：开始界面房间配置 Mode=1 时启用）。
    //   这三个是运行时状态（自动属性，不序列化到 Inspector），来源见 Awake 的 GameFace.EXMode 读取。
    public bool IsNetwork { get; private set; } = false;     // GameFace.EXMode（房间 Mode=1）
    public bool IsRedSide { get; private set; } = true;      // GameFace.MyColor（房主=红）
    public bool NetworkFillAI { get; private set; } = false; // 房间勾选填充人机且对手缺席 → 黑方由本端AI执子
    private EXRequest exRequest;                             // EX 网络请求通道（Awake 时 AddComponent）
    private bool netBeginReceived = false;                   // 已收到 EXBegin（对表完成，倒计时进行中/已开局）
    private long syncOffsetTicks = 0;                        // 服务器时钟 − 本地时钟 偏移（SNTP估算，ticks）
    private long netStartTicks = 0;                          // EXBegin 的 T0（联机蓝将掷骰种子，双端一致）
    private int syncProbesDone = 0;                          // 已完成的探测次数
    private long bestProbeRtt = long.MaxValue;               // 最小 RTT（对应最优偏移估计）
    private int nextActionSeq = 1;                           // 期望收到的下一个动作序号
    private readonly Dictionary<int, EXActionPack> pendingActions = new Dictionary<int, EXActionPack>();

    /// <summary>联机模式是否已可操作（单机恒 true；联机需完成对表）</summary>
    public bool NetPlayable => !IsNetwork || netBeginReceived;

    // ==================== 走子流程状态（复刻 选择象棋 原版输入） ====================
    private GameObject 选择棋子实例;          // 当前生成的高亮选择框实例
    private int SelectedID = -1;              // 当前选中的棋子ID，-1=未选中
    private int SelectedID1 = -1;             // 移动动画中的临时ID
    public bool AllowMove { get; private set; } = false;   // 是否正在播放移动动画
    private GameObject SelectedChessObj;      // 当前选中的棋子GameObject
    private Vector3 ClickPosition;            // 棋子移动目标(世界坐标)
    private Vector3 LocalTargetPos;           // 棋子移动目标(本地坐标)
    private int pendingCaptureID = -1;        // 动画结束后要隐藏的被吃棋子ID
    private float moveAnimStartTime;          // 本次移动动画开始时间
    private bool moveAnimTimerStarted;        // 是否已记录本次动画开始时间
    private const float MOVE_ANIM_MIN_TIME = 0.12f;  // 最短动画时长，避免近距离走子像瞬移

    private bool IsIllegal = false;   private float TimeCounter = 0;   // 警告1计时
    private bool IsIllegal2 = false;  private float TimeCounter2 = 0;  // 警告2计时

    private ChessManager cm;               // 棋子预制体引用（生成新棋子用）

    private bool gameOver = false;
    /// <summary>EX 的 AI 是轻量同步决策：打分只在 RTUnit 快照上模拟，不改 ChessArray，
    /// 不会让死亡检查读到中间态，因此恒为 false（死亡检查兼容查询）。</summary>
    public bool IsAIThinkingState => false;

    // ==================== 计时与阶段（正计时） ====================
    private float gameStartTime;
    private int lastPhase = -1;
    private int lastShownSecond = -1;
    private int currentPhase = 0;          // 当前阶段（军饷收入速率用）
    private int creditedSeconds = 0;       // ★军饷按秒入账：已发饷的整秒数（第 k 秒按 (k-1) 时刻的阶段速率）

    // ==================== 军饷与卡槽部署（EX 资源规则，数值取自 RTConfig） ====================
    private float redRes;                  // 红方军饷
    private float blackRes;                // 黑方军饷（人机模式由 AI 花费；自由模式玩家双控）
    private bool placingDeploy = false;    // 正在部署选点（左键放、右键取消）
    private int placingCard = -1;          // 部署中的卡槽序号（0车 1马 2炮 3象 4仕 5卒）
    private readonly float[] cardCdUntil = new float[6];   // 各卡槽的 CD 截止时间
    private readonly float[] cardCdTotal = new float[6];   // 各卡槽本次 CD 总时长（恢复进度用）
    private int nextExtraId = 32;          // 生成的新棋子 id 从 32 开始（标准棋子 0-31）
    private readonly Dictionary<int, float> pieceCdUntil = new Dictionary<int, float>();  // 棋子部署 CD（灰→亮动画用）
    private readonly Dictionary<int, float> pieceCdStart = new Dictionary<int, float>();

    // ==================== 走子 CD（同类每方共用一个计时，EX 设计） ====================
    // key = 红方 0+类型 / 黑方 100+类型；走一个车，己方两个车同时进 CD
    private readonly Dictionary<int, float> typeCdUntil = new Dictionary<int, float>();
    private readonly Dictionary<int, float> typeCdStart = new Dictionary<int, float>();

    private static readonly Color PieceCdDark = new Color(0.15f, 0.13f, 0.10f);   // CD 最暗态
    private static readonly Color PieceCdBright = Color.white;                    // CD 恢复态

    private static int TypeKey(bool red, ChessManager.Chess.ChessType t) =>
        (red ? 0 : 100) + (int)t;

    private void SetTypeCd(bool red, ChessManager.Chess.ChessType t, float duration)
    {
        int k = TypeKey(red, t);
        float end = Time.time + duration;
        if (!typeCdUntil.TryGetValue(k, out float old) || end > old) typeCdUntil[k] = end;
        typeCdStart[k] = Time.time;
    }

    public float TypeCdRemaining(bool red, ChessManager.Chess.ChessType t)
    {
        int k = TypeKey(red, t);
        return typeCdUntil.TryGetValue(k, out float end) ? Mathf.Max(0f, end - Time.time) : 0f;
    }

    /// <summary>部署卡槽 CD 时长随阶段变化（RTConfig）：解锁期60s → 加速期30s → 减缓期90s。</summary>
    private float CardDeployCd()
    {
        return currentPhase == 1 ? RTConfig.DeployCdT1
             : currentPhase == 2 ? RTConfig.DeployCdT2
             : RTConfig.DeployCdT3;
    }

    /// <summary>卡槽剩余 CD 秒数。</summary>
    public float CardCdRemaining(int i) =>
        (i < 0 || i >= cardCdUntil.Length) ? 0f : Mathf.Max(0f, cardCdUntil[i] - Time.time);

    /// <summary>
    /// 卡槽当前是否可用（阶段规则，与 OnCardClicked/TryDeployAtScreen/AIDeployAt 一致）：
    /// 部署解锁期(45s~15min，阶段 1~3) 可用，CD 随阶段 60/30/90；
    /// 未解锁(0~45s) 与 禁止部署(15min后) 不可用（卡槽保持全暗）。
    /// </summary>
    public bool CardAvailable(int i) => currentPhase >= 1 && currentPhase <= 3;

    /// <summary>
    /// 卡槽 CD 恢复进度（RTUI 的"底部变亮逐渐上升"动画用）：
    /// 0 = 刚进入 CD（全暗）→ 1 = 恢复完成（全亮）。
    /// </summary>
    public float CardCdProgress(int i)
    {
        float remain = CardCdRemaining(i);
        if (remain <= 0f) return 1f;
        return Mathf.Clamp01(1f - remain / Mathf.Max(cardCdTotal[i], 0.01f));
    }

    /// <summary>是否处于部署选点模式（RTUI 拖动流程用它屏蔽卡槽点击）。</summary>
    public bool IsPlacingDeploy => placingDeploy;

    // ════════════ EX 人机：暴露给 RTAIPlayer 的只读钩子 ════════════

    public bool GameOver => gameOver;
    public bool HasAI => aiPlayer != null;
    public float Elapsed => Time.time - gameStartTime;
    public float BlackRes => blackRes;
    public float LastRedActionTime => lastRedActionTime;
    public int CurrentPhase => currentPhase;

    /// <summary>棋子部署 CD 剩余秒数（灰→亮动画期间不可选中/不可动）。</summary>
    public float PieceCdRemaining(int id) =>
        pieceCdUntil.TryGetValue(id, out float end) ? Mathf.Max(0f, end - Time.time) : 0f;

    /// <summary>黑方 AI 卡槽 CD 剩余秒数。</summary>
    public float BlackCardCdRemaining(int i) =>
        (i < 0 || i >= blackCardCdUntil.Length) ? 0f : Mathf.Max(0f, blackCardCdUntil[i] - Time.time);

    private void Awake()
    {
        Instance = this;

        // RTUI 引用兜底（场景接线遗漏时按类型查找）+ 反向绑定
        if (ui == null) ui = FindObjectOfType<RTUI>();
        if (ui != null) ui.Bind(this);

        // ChessManager 引用（取红方棋子预制体）
        cm = GetComponent<ChessManager>();
        if (cm == null) cm = FindObjectOfType<ChessManager>();

        // 选择框实例化（与 选择象棋.Awake 同款）
        if (选择框 != null && 选择棋子实例 == null)
        {
            选择棋子实例 = Instantiate(选择框);
            选择棋子实例.SetActive(false);
        }

        if (WorringSign1 != null) WorringSign1.SetActive(false);
        else Debug.LogWarning("[RT] WorringSign1 未赋值，跳过");
        if (WorringSign2 != null) WorringSign2.SetActive(false);
        else Debug.LogWarning("[RT] WorringSign2 未赋值，跳过");

        if (ChessBoardTransform == null)
            Debug.LogError("[RT] ChessBoardTransform 未赋值，坐标换算会失败！");

        // 军饷初始值（RTConfig：开局 30，上限 120，按阶段 2/3/5 每秒收入，红黑同速率）
        redRes = RTConfig.StartResource;
        blackRes = RTConfig.StartResource;
        if (ui != null) ui.UpdateRes(redRes, blackRes);

        // ★开局：双方车/马/炮全部进入同类共享 CD（EX 设计）
        foreach (ChessManager.Chess c in ChessManager.ChessArray)
        {
            if (c == null || c.Is_Dead) continue;
            if (c.Type == ChessManager.Chess.ChessType.车 ||
                c.Type == ChessManager.Chess.ChessType.马 ||
                c.Type == ChessManager.Chess.ChessType.炮)
                SetTypeCd(c.Is_Red, c.Type, RTConfig.CdOf(c.Type));
        }

        gameStartTime = Time.time;
        UpdatePhaseUI(true);

        // ★EX 联机：读取 RoomWaitUIControl 写入的静态标记（房间 Mode=1 时进入联机分支）
        IsNetwork = GameFace.EXMode;
        bool useLocalAI = AIEnabled;   // 单机人机/自由双控的开关（Inspector）
        if (IsNetwork)
        {
            IsRedSide = (GameFace.MyColor != "Black");
            NetworkFillAI = GameFace.EXFillAI && IsRedSide;
            // 联机时：普通联机不开 AI；勾选填充人机且无对手 → 房主端黑方由本地AI执子
            useLocalAI = NetworkFillAI;
            Debug.Log($"[RT] EX联机模式: 我执{(IsRedSide ? "红" : "黑")}, FillAI={NetworkFillAI}");

            exRequest = gameObject.AddComponent<EXRequest>();
            exRequest.OnResponseCallback = OnEXResponse;
            StartCoroutine(NetSyncCoroutine());
        }

        // ★EX 人机：默认 AI 执黑（难度：联机填充AI用配置界面的下拉框选择，
        //   单机人机用开始界面写入的 PlayerPrefs.Difficulty）；
        //   Inspector 取消勾选 AIEnabled 可回到"自由双控"模式
        if (useLocalAI)
        {
            string diff = (IsNetwork && !string.IsNullOrEmpty(GameFace.EXFillAIDifficulty))
                ? GameFace.EXFillAIDifficulty
                : PlayerPrefs.GetString("Difficulty", "Normal");
            aiPlayer = new RTAIPlayer(this, diff);
            Debug.Log($"[RT] {(IsNetwork ? "EX联机填充AI" : "EX人机模式")}就绪：AI 执黑，难度 {diff}");
        }
        else if (IsNetwork)
        {
            Debug.Log($"[RT] EX联机模式就绪：我执{(IsRedSide ? "红" : "黑")}，对手为真人玩家");
        }
        else
        {
            Debug.Log("[RT] EX自由模式就绪：无AI，红黑双方由玩家操控，正计时开始");
        }

        // ★2026-12-01 蓝将彩蛋：开局掷骰，命中则把黑方"将"换成蓝色皮肤
        StartCoroutine(ApplyBlueGeneralCoroutine());
    }

    private void Update()
    {
        // ========== 阶段1: 移动动画播放 ==========
        if (AllowMove)
        {
            if (!moveAnimTimerStarted)
            {
                moveAnimStartTime = Time.time;
                moveAnimTimerStarted = true;
            }

            // 向目标位置移动（速度 10，与原版一致）
            SelectedChessObj.transform.position = Vector3.MoveTowards(
                SelectedChessObj.transform.position, ClickPosition, Time.deltaTime * 10f);

            // 到达目标，且至少播放 MOVE_ANIM_MIN_TIME 秒
            if (Vector3.Distance(SelectedChessObj.transform.position, ClickPosition) < 0.1f &&
                Time.time - moveAnimStartTime >= MOVE_ANIM_MIN_TIME)
            {
                SelectedChessObj.transform.position = ClickPosition;
                moveAnimTimerStarted = false;
                ChessManager.ChessArray[SelectedID1].Vec_X = LocalTargetPos.x;
                ChessManager.ChessArray[SelectedID1].Vec_Y = LocalTargetPos.y;

                // 音效：在状态被清理前记录本步信息（走子颜色/是否吃子）
                bool sfxMoverRed = ChessManager.ChessArray[SelectedID1].Is_Red;
                bool sfxCapture = (pendingCaptureID != -1);

                // 动画结束时隐藏被吃的棋子(SetActive(false))
                if (pendingCaptureID != -1)
                {
                    if (ChessManager.ChessArray[pendingCaptureID] != null &&
                        ChessManager.ChessArray[pendingCaptureID].Obj != null)
                    {
                        ChessManager.ChessArray[pendingCaptureID].Obj.SetActive(false);
                    }
                    pendingCaptureID = -1;
                }

                // 清理动画状态
                AllowMove = false;
                SelectedID = -1;
                SelectedID1 = -1;
                SelectedChessObj = null;

                // 落地声：吃子播capture，普通落子播move
                AudioManager.PlaySfx(sfxCapture ? "capture" : "move");

                // 将帅被吃 → 结算（EX 的唯一胜负条件）
                CheckGameOver();
                if (!gameOver) PlayCheckSoundIfCheck(sfxMoverRed);
            }
            return;  // 动画期间禁止玩家操作
        }

        // ========== 阶段1.5: 卡槽部署模式输入（左键选落点，右键取消） ==========
        if (placingDeploy && !gameOver && NetPlayable)
        {
            if (Input.GetMouseButtonDown(1))
            {
                placingDeploy = false;
                if (ui != null) ui.ShowMessage("已取消部署");
                return;
            }
            if (Input.GetMouseButtonDown(0))
            {
                HandleDeployClick();
                return;
            }
        }

        // ========== 阶段2: 玩家鼠标点击（原版输入流程，无回合限制） ==========
        if (Input.GetMouseButtonDown(0) && !gameOver && NetPlayable)
        {
            Vector2 MousePosition = Camera.main.ScreenToWorldPoint(Input.mousePosition);
            RaycastHit2D hit = Physics2D.Raycast(MousePosition, Vector2.zero);

            if (hit.collider != null)
            {
                // --- 情况A：当前没有选中棋子 → 选中一个 ---
                // 无回合限制；人机模式下黑棋不可选（下方拦截），自由双控模式红黑都可选
                if (SelectedID == -1)
                {
                    if (hit.transform.tag == "红棋" || hit.transform.tag == "黑棋")
                    {
                        int clickedId = ToolManager.GetChessId(hit.transform.gameObject);

                        // ★执子限制（2026-11-30 统一）：联机按阵营；人机模式黑棋归AI
                        bool clickedRed = ChessManager.ChessArray[clickedId] != null &&
                                          ChessManager.ChessArray[clickedId].Is_Red;
                        bool selectable = IsNetwork
                            ? (clickedRed == IsRedSide)
                            : (aiPlayer == null || clickedRed);
                        if (!selectable)
                        {
                            if (ui != null) ui.ShowMessage(IsNetwork
                                ? "该棋子由对手执子"
                                : "人机模式下黑方由 AI 执子");
                            return;
                        }

                        // ★部署 CD 中的棋子不可选中（与"灰→亮"动画对应）
                        if (pieceCdUntil.ContainsKey(clickedId) && Time.time < pieceCdUntil[clickedId])
                        {
                            if (ui != null)
                                ui.ShowMessage("该棋子部署冷却中 " +
                                    (pieceCdUntil[clickedId] - Time.time).ToString("F1") + "s");
                            return;
                        }

                        SelectedID = clickedId;
                        SelectedChessObj = hit.transform.gameObject;
                        选择棋子实例.transform.position = hit.transform.position;
                        选择棋子实例.SetActive(true);

                        // ★同类 CD 中：仍可选中（原版 UX），提示剩余时间
                        float selCd = TypeCdRemaining(ChessManager.ChessArray[SelectedID].Is_Red,
                                                      ChessManager.ChessArray[SelectedID].Type);
                        if (selCd > 0f && ui != null)
                            ui.ShowMessage(ChessManager.ChessArray[SelectedID].Type + " 冷却中 " +
                                           selCd.ToString("F1") + "s（结束后可走）");

                        // 音效：选中棋子成功
                        AudioManager.PlaySfx("select");
                    }
                }
                // --- 情况B：已经选中了棋子 → 尝试移动/吃子/换选 ---
                else
                {
                    选择棋子实例.SetActive(false);

                    // ---- B1: 点击棋盘空位 → 普通移动 ----
                    if (hit.transform.tag == "棋盘")
                    {
                        var mover = ChessManager.ChessArray[SelectedID];
                        float cost = RTConfig.CostOf(mover.Type);
                        float pool = mover.Is_Red ? redRes : blackRes;

                        // ★走子 CD：同类每方共用一个计时，冷却中不能走
                        float cdRemain = TypeCdRemaining(mover.Is_Red, mover.Type);
                        if (cdRemain > 0f)
                        {
                            if (ui != null) ui.ShowMessage(mover.Type + " 冷却中 " + cdRemain.ToString("F1") + "s");
                            return;
                        }

                        // ★走子扣费
                        if (pool < cost)
                        {
                            if (ui != null) ui.ShowMessage((mover.Is_Red ? "红" : "黑") + "方军饷不足（" + mover.Type + "需要 " + cost + "）");
                            return;
                        }

                        // ★走法合法性：RTMoveGen（无送将预检，允许弃将，吃将即胜）
                        Vector3 localTargetPos = ChessBoardTransform.InverseTransformPoint(hit.point);
                        if (RTMoveGen.CheckMoveRules(SelectedID, localTargetPos.x, localTargetPos.y, -1))
                        {
                            // ★联机：本机动作只上报（Exaction），服务端定序广播回来后
                            //   经 ExecuteMove 统一执行（自己+对手同一入口，保证一致）
                            if (IsNetwork)
                            {
                                int ntx = ToolManager.ChangeToLineX(localTargetPos.x);
                                int nty = ToolManager.ChangeToLineY(localTargetPos.y);
                                exRequest.SendEXMove(SelectedID, ntx, nty, IsRedSide ? 1 : 2);
                                SelectedID = -1;
                                选择棋子实例.SetActive(false);
                                return;
                            }

                            AllowMove = true;

                            // 坐标转换：本地坐标 → 逻辑坐标 → 居中本地坐标 → 世界坐标(动画目标)
                            int targetLogY = ToolManager.ChangeToLineY(localTargetPos.y);
                            int targetLogX = ToolManager.ChangeToLineX(localTargetPos.x);

                            float centeredX = ToolManager.ChangeBackX(targetLogX);
                            float centeredY = ToolManager.ChangeBackY(targetLogY);
                            LocalTargetPos = new Vector3(centeredX, centeredY, 0);
                            ClickPosition = ChessBoardTransform.TransformPoint(new Vector3(centeredX, centeredY, -2f));

                            // ★扣军饷 + 走子 CD（同类每方共用）
                            if (mover.Is_Red) redRes -= cost; else blackRes -= cost;
                            if (ui != null) ui.UpdateRes(redRes, blackRes);
                            SetTypeCd(mover.Is_Red, mover.Type, RTConfig.CdOf(mover.Type));
                            lastRedActionTime = Time.time;   // ★人机：记录玩家行动时间（AI 观察期起点）

                            SelectedID1 = SelectedID;
                            SelectedID = -1;
                        }
                        else
                        {
                            IsIllegal = true; WorringSign1.SetActive(true); SelectedID = -1;
                        }
                    }
                    // ---- B2: 点击了棋子 → 吃子或换选 ----
                    else if (hit.transform.tag == "红棋" || hit.transform.tag == "黑棋")
                    {
                        int targetChessId = ToolManager.GetChessId(hit.transform.gameObject);

                        // 点的是自己人 → 切换选中
                        if (ChessManager.ChessArray[SelectedID].Is_Red == ChessManager.ChessArray[targetChessId].Is_Red)
                        {
                            SelectedID = targetChessId;
                            SelectedChessObj = hit.transform.gameObject;
                            选择棋子实例.transform.position = hit.transform.position;
                            选择棋子实例.SetActive(true);
                            AudioManager.PlaySfx("select");
                            return;
                        }

                        // 点的是敌人 → 尝试吃子
                        Vector3 localTargetPos = ChessBoardTransform.InverseTransformPoint(hit.point);
                        var mover = ChessManager.ChessArray[SelectedID];
                        float cost = RTConfig.CostOf(mover.Type);
                        float pool = mover.Is_Red ? redRes : blackRes;

                        // ★走子 CD：同类每方共用，冷却中不能走
                        float cdRemain = TypeCdRemaining(mover.Is_Red, mover.Type);
                        if (cdRemain > 0f)
                        {
                            if (ui != null) ui.ShowMessage(mover.Type + " 冷却中 " + cdRemain.ToString("F1") + "s");
                            return;
                        }

                        // ★走子扣费
                        if (pool < cost)
                        {
                            if (ui != null) ui.ShowMessage((mover.Is_Red ? "红" : "黑") + "方军饷不足（" + mover.Type + "需要 " + cost + "）");
                            return;
                        }

                        // ★走法合法性：RTMoveGen（无送将预检，允许弃将，吃将即胜）
                        if (RTMoveGen.CheckMoveRules(SelectedID, localTargetPos.x, localTargetPos.y, targetChessId))
                        {
                            // ★联机：本机吃子只上报（护驾/同归于尽/结算在双方执行时统一判定）
                            if (IsNetwork)
                            {
                                int ntx = ToolManager.ChangeToLineX(localTargetPos.x);
                                int nty = ToolManager.ChangeToLineY(localTargetPos.y);
                                exRequest.SendEXMove(SelectedID, ntx, nty, IsRedSide ? 1 : 2);
                                SelectedID = -1;
                                选择棋子实例.SetActive(false);
                                return;
                            }

                            // ★护驾判定（先算好再扣费）：吃将时守方还有活仕 →
                            //   最近的仕与来犯者同归于尽（2026-11-30 规则），将帅存活；
                            //   攻击不退款、不进走子CD（攻击者已阵亡）
                            var targetChess = ChessManager.ChessArray[targetChessId];
                            int guardId = -1;
                            bool guardIntercept = false;
                            if (targetChess.Type == ChessManager.Chess.ChessType.帅)
                            {
                                guardId = FindNearestLiveAdvisor(targetChess.Is_Red, targetChess);
                                guardIntercept = guardId != -1;
                            }

                            // ★扣军饷（护驾也不退款——攻击尝试照常计费）
                            if (mover.Is_Red) redRes -= cost; else blackRes -= cost;
                            if (ui != null) ui.UpdateRes(redRes, blackRes);

                            if (guardIntercept)
                            {
                                // ★2026-11-30 规则：护驾同归于尽——最近的仕与来犯者一起阵亡，将帅存活
                                var guard = ChessManager.ChessArray[guardId];
                                guard.Is_Dead = true;
                                if (guard.Obj != null) guard.Obj.SetActive(false);
                                mover.Is_Dead = true;
                                if (mover.Obj != null) mover.Obj.SetActive(false);
                                if (ui != null) ui.ShowMessage("护驾！仕与来犯者同归于尽");
                                AudioManager.PlaySfx("capture");
                                lastRedActionTime = Time.time;   // ★人机：护驾攻击也算玩家行动
                                SelectedID = -1;
                                选择棋子实例.SetActive(false);
                                return;   // 将帅存活；攻击者与仕双双阵亡，无需走子CD
                            }

                            // 标记死亡，但不Destroy，等动画结束再隐藏
                            ChessManager.ChessArray[targetChessId].Is_Dead = true;
                            pendingCaptureID = targetChessId;
                            AllowMove = true;

                            int targetLogY = ToolManager.ChangeToLineY(localTargetPos.y);
                            int targetLogX = ToolManager.ChangeToLineX(localTargetPos.x);

                            float centeredX = ToolManager.ChangeBackX(targetLogX);
                            float centeredY = ToolManager.ChangeBackY(targetLogY);
                            LocalTargetPos = new Vector3(centeredX, centeredY, 0);
                            ClickPosition = ChessBoardTransform.TransformPoint(new Vector3(centeredX, centeredY, -2f));

                            // ★走子 CD：同类每方共用，吃子攻方加成（车/炮 1.5s，其余 0.8s）
                            float extra = (mover.Type == ChessManager.Chess.ChessType.车 ||
                                           mover.Type == ChessManager.Chess.ChessType.炮)
                                          ? RTConfig.CaptureExtraCdHeavy : RTConfig.CaptureExtraCd;
                            SetTypeCd(mover.Is_Red, mover.Type, RTConfig.CdOf(mover.Type) + extra);
                            lastRedActionTime = Time.time;   // ★人机：记录玩家行动时间（AI 观察期起点）

                            SelectedID1 = SelectedID;
                            SelectedID = -1;
                        }
                        else
                        {
                            IsIllegal = true; WorringSign1.SetActive(true); SelectedID = -1;
                        }
                    }
                    else
                    {
                        SelectedID = -1;  // 点了其他东西，取消选中
                    }
                }
            }
        }

        // ========== 阶段2.5: EX 人机 —— 黑方 AI 决策（实时模式，与玩家并行行动） ==========
        // 暂停（死亡检查 ESC）会禁用本组件 → Update 停 → AI 自动停；动画期间不决策。
        if (aiPlayer != null && !gameOver && !AllowMove && NetPlayable && Elapsed >= 0)
            aiPlayer.Tick();

        // ========== 阶段3: UI警告计时器 ==========
        if (IsIllegal)
        {
            TimeCounter += Time.deltaTime;
            if (TimeCounter >= 1) { WorringSign1.SetActive(false); TimeCounter = 0; IsIllegal = false; }
        }
        else if (IsIllegal2)
        {
            TimeCounter2 += Time.deltaTime;
            if (TimeCounter2 >= 1) { WorringSign2.SetActive(false); TimeCounter2 = 0; IsIllegal2 = false; }
        }

        // ========== 阶段4: 正计时 + 阶段提示 ==========
        UpdatePhaseUI(false);

        // ========== 阶段5: 军饷收入（★2026-11-30 按秒入账；红黑同速率；游戏结束后停止） ==========
        // 每满一整秒，一次性加该秒所属阶段的速率：第 k 秒覆盖 (k-1, k]，按其起点
        // (k-1 秒时刻) 所处阶段取速率。入账是整秒离散事件，单机/联机（按统一时钟
        // 推导）天然一致，不再有逐帧浮点累加的漂移。
        if (!gameOver && NetPlayable)
        {
            int elapsedSec = Mathf.FloorToInt(Elapsed);
            bool paid = false;
            while (creditedSeconds < elapsedSec)
            {
                creditedSeconds++;
                int secStart = creditedSeconds - 1;                       // 该秒的起点时刻
                float rate = secStart < RTConfig.T1Start ? RTConfig.IncomeT0
                           : secStart < RTConfig.T2Start ? RTConfig.IncomeT1
                           : RTConfig.IncomeT2;
                if (redRes < RTConfig.ResourceCap) redRes = Mathf.Min(RTConfig.ResourceCap, redRes + rate);
                if (blackRes < RTConfig.ResourceCap) blackRes = Mathf.Min(RTConfig.ResourceCap, blackRes + rate);
                paid = true;
            }
            if (paid && ui != null) ui.UpdateRes(redRes, blackRes);
        }

        // ========== 阶段6: 棋子 CD 渐亮动画（走子CD + 部署CD，由最暗到亮） ==========
        UpdatePieceCdVisuals();
    }

    /// <summary>
    /// 棋子 CD 渐亮动画（由最暗到亮）：同时覆盖两类 CD——
    /// ① 走子 CD（同类每方共用，同型的两枚棋子一起渐亮）；
    /// ② 部署 CD（新生成的棋子，2 秒）。
    /// 单枚棋子取两者中更暗的进度，全部结束后恢复纯白。
    /// </summary>
    private void UpdatePieceCdVisuals()
    {
        // 清理到期的部署 CD 条目
        List<int> finishedPieces = null;
        foreach (var kvp in pieceCdUntil)
            if (Time.time >= kvp.Value)
            {
                finishedPieces ??= new List<int>();
                finishedPieces.Add(kvp.Key);
            }
        if (finishedPieces != null)
            foreach (int id in finishedPieces)
            {
                pieceCdUntil.Remove(id);
                pieceCdStart.Remove(id);
            }

        int count = ChessManager.ChessArray.Length;
        for (int i = 0; i < count; i++)
        {
            var c = ChessManager.ChessArray[i];
            if (c == null || c.Obj == null) continue;
            var sr = c.Obj.GetComponentInChildren<SpriteRenderer>();
            if (sr == null) continue;

            // 恢复进度：1=全亮，越小越暗（走子CD 与 部署CD 取更暗者）
            float frac = 1f;

            int tk = TypeKey(c.Is_Red, c.Type);
            if (typeCdUntil.TryGetValue(tk, out float tend) && Time.time < tend)
            {
                float tstart = typeCdStart.TryGetValue(tk, out float s0) ? s0 : tend - 0.01f;
                frac = Mathf.Min(frac, Mathf.Clamp01(1f - (tend - Time.time) / Mathf.Max(tend - tstart, 0.01f)));
            }
            if (pieceCdUntil.TryGetValue(i, out float pend) && Time.time < pend)
            {
                float pstart = pieceCdStart.TryGetValue(i, out float s1) ? s1 : pend - 0.01f;
                frac = Mathf.Min(frac, Mathf.Clamp01(1f - (pend - Time.time) / Mathf.Max(pend - pstart, 0.01f)));
            }

            if (frac >= 1f)
            {
                if (sr.color != PieceCdBright) sr.color = PieceCdBright;
            }
            else
            {
                sr.color = Color.Lerp(PieceCdDark, PieceCdBright, frac);
            }
        }
    }

    // ════════════════════════════════════════════════════════════════
    //  卡槽部署（点卡槽 → 选落点 → 扣费/CD）
    //  流程：RTUI 检测到卡槽点击 → OnCardClicked 进入部署选点模式 →
    //        Update 的部署分支处理落点点击 → 校验（空格/己方半场/军饷）→
    //        传送最近的同类型红方棋子 → 扣军饷 + 卡槽进入 CD。
    // ════════════════════════════════════════════════════════════════

    /// <summary>RTUI 检测到卡槽点击时调用（卡槽序号：0车 1马 2炮 3象 4仕 5卒）。</summary>
    public void OnCardClicked(int cardIndex)
    {
        if (gameOver || placingDeploy) return;
        if (cardIndex < 0 || cardIndex >= cardCdUntil.Length) return;

        // ★阶段限制：开局 45 秒内部署未解锁（2026-11-30 由 90 秒提前）
        if (currentPhase < 1)
        {
            if (ui != null) ui.ShowMessage("部署 " +
                Mathf.CeilToInt(RTConfig.T1Start - (Time.time - gameStartTime)) + " 秒后解锁");
            return;
        }
        // ★阶段限制：15 分钟部署禁止（阶段 1~3 均可部署，CD 由 CardDeployCd 区分）
        if (currentPhase >= 4)
        {
            if (ui != null) ui.ShowMessage("部署已禁止（最终阶段）");
            return;
        }

        // 卡槽 CD 中
        if (Time.time < cardCdUntil[cardIndex])
        {
            if (ui != null) ui.ShowMessage("该卡槽冷却中 " + CardCdRemaining(cardIndex).ToString("F1") + "s");
            return;
        }

        // 军饷检查
        if (redRes < RTConfig.RedeployCost)
        {
            if (ui != null) ui.ShowMessage("军饷不足（部署需要 " + RTConfig.RedeployCost + "）");
            return;
        }

        // 进入部署选点模式（取消当前选子，避免两套输入打架）
        placingDeploy = true;
        placingCard = cardIndex;
        SelectedID = -1;
        选择棋子实例.SetActive(false);
        if (ui != null)
            ui.ShowMessage("部署" + RTUI.CardTypes[cardIndex] + "：点击己方半场空格（右键取消）");
        AudioManager.PlaySfx("select");
    }

    /// <summary>部署模式下的棋盘点击：委托给统一入口（失败保持部署模式继续选点）。</summary>
    private void HandleDeployClick()
    {
        bool ok = TryDeployAtScreen(Input.mousePosition, placingCard);
        if (ok) placingDeploy = false;
    }

    /// <summary>
    /// ★部署统一入口（点击选点 与 卡槽拖动 松手 两种方式都走这里）。
    /// 校验：棋盘空格 / 己方半场 / 军饷 / 车马炮限产 → 在落点生成一枚新的红方棋子，
    /// 扣军饷 + 卡槽 CD + 新棋子进入部署 CD（灰→亮渐变动画）。
    /// 返回 true = 部署成功。
    /// </summary>
    public bool TryDeployAtScreen(Vector3 screenPos, int cardIndex)
    {
        if (cardIndex < 0 || cardIndex >= cardCdUntil.Length) return false;

        // ★阶段限制（与点击路径一致）
        if (currentPhase < 1)
        {
            if (ui != null) ui.ShowMessage("部署 " +
                Mathf.CeilToInt(RTConfig.T1Start - (Time.time - gameStartTime)) + " 秒后解锁");
            return false;
        }
        // ★阶段限制：15 分钟部署禁止（与 OnCardClicked 同规则）
        if (currentPhase >= 4)
        {
            if (ui != null) ui.ShowMessage("部署已禁止（最终阶段）");
            return false;
        }
        if (Time.time < cardCdUntil[cardIndex])
        {
            if (ui != null) ui.ShowMessage("该卡槽冷却中 " + CardCdRemaining(cardIndex).ToString("F1") + "s");
            return false;
        }

        var deployType = RTUI.CardTypes[cardIndex];

        Vector2 MousePosition = Camera.main.ScreenToWorldPoint(screenPos);
        RaycastHit2D hit = Physics2D.Raycast(MousePosition, Vector2.zero);

        // ★放宽拖放容差：优先用物理命中的精确位置；没命中棋盘格时
        //   直接用鼠标世界坐标反算最近格（棋盘上任意一点都能吸附到格子）
        Vector2 samplePos = MousePosition;
        if (hit.collider != null) samplePos = hit.point;

        Vector3 localTargetPos = ChessBoardTransform.InverseTransformPoint(samplePos);
        int targetLogX = ToolManager.ChangeToLineX(localTargetPos.x);
        int targetLogY = ToolManager.ChangeToLineY(localTargetPos.y);
        if (targetLogX < 0 || targetLogX > 8 || targetLogY < 0 || targetLogY > 9)
        {
            if (ui != null) ui.ShowMessage("目标坐标越界");
            return false;
        }

        // 己方半场（红方：行 0~4）
        if (targetLogY > 4)
        {
            if (ui != null) ui.ShowMessage("只能部署到己方半场（红方下半区）");
            return false;
        }

        // 空格检查
        if (ToolManager.GetChessId(targetLogX, targetLogY) != -1)
        {
            if (ui != null) ui.ShowMessage("目标格已有棋子");
            return false;
        }

        // ★2026-11-30：取消车/马/炮限产，只受卡槽CD与军饷约束
        // 费用 = RTConfig.CostOf(棋子类型)：车16 马10 炮12 象6 士6 卒4（调平衡改 RTConfig）
        float cost = RTConfig.CostOf(deployType);
        if (redRes < cost)
        {
            if (ui != null) ui.ShowMessage("军饷不足（" + deployType + "需要 " + cost + "）");
            return false;
        }

        // ★联机：部署动作只上报，广播回来经 ExecuteDeploy 统一生成
        if (IsNetwork)
        {
            exRequest.SendEXDeploy(cardIndex, targetLogX, targetLogY, IsRedSide ? 1 : 2);
            if (ui != null) ui.ShowMessage("部署请求已发送");
            AudioManager.PlaySfx("select");
            return true;
        }

        // 扣军饷 + 生成新棋子
        redRes -= cost;
        if (ui != null) ui.UpdateRes(redRes, blackRes);
        SpawnRedPiece(deployType, targetLogX, targetLogY);

        // 卡槽 CD（随阶段 60/30/90，RTConfig.DeployCdT*）+ 新棋子部署 CD（灰→亮渐变动画）
        float cardCd = CardDeployCd();
        cardCdUntil[cardIndex] = Time.time + cardCd;
        cardCdTotal[cardIndex] = cardCd;
        lastRedActionTime = Time.time;   // ★人机：部署也算玩家行动（AI 观察期起点）

        AudioManager.PlaySfx("join");
        if (ui != null) ui.ShowMessage("部署完成（-" + cost + " 军饷）");
        Debug.Log($"[RT] 部署: 新{deployType}(id{nextExtraId - 1}) → ({targetLogX},{targetLogY})，扣军饷 {cost}");
        return true;
    }

    /// <summary>
    /// 在落点生成一枚新的红方棋子：
    /// 1. 用 ChessManager 的红方预制体实例化表现对象（tag=红棋，可正常点击选中）；
    /// 2. ChessManager.ChessArray 动态扩容，追加新 Chess（id 32+）；
    /// 3. 新棋子进入部署 CD（由最暗到亮的渐亮动画）。
    /// </summary>
    private void SpawnRedPiece(ChessManager.Chess.ChessType type, int tx, int ty)
    {
        GameObject prefab = type switch
        {
            ChessManager.Chess.ChessType.车 => cm.红车,
            ChessManager.Chess.ChessType.马 => cm.红马,
            ChessManager.Chess.ChessType.炮 => cm.红炮,
            ChessManager.Chess.ChessType.象 => cm.红相,
            ChessManager.Chess.ChessType.士 => cm.红士,
            ChessManager.Chess.ChessType.卒 => cm.红兵,
            _ => null,
        };
        if (prefab == null)
        {
            Debug.LogError("[RT] 找不到红方棋子预制体，无法部署");
            return;
        }

        GameObject obj = Instantiate(prefab);
        obj.transform.SetParent(ChessBoardTransform, false);
        obj.transform.localScale = new Vector3(0.5f, 0.5f, 1f);
        obj.tag = "红棋";
        // ★与 ChessManager.Init 同款：排序层级 1，保证在棋盘图层之上
        var srNew = obj.GetComponentInChildren<SpriteRenderer>();
        if (srNew != null) srNew.sortingOrder = 1;

        float px = ToolManager.ChangeBackX(tx);
        float py = ToolManager.ChangeBackY(ty);
        obj.transform.position = ChessBoardTransform.TransformPoint(new Vector3(px, py, -2f));

        // ChessArray 动态扩容（RTMoveGen/选中/点击等全部按 Length 动态读取）
        ChessManager.Chess[] oldArr = ChessManager.ChessArray;
        int newId = oldArr.Length;
        var chess = new ChessManager.Chess(newId, true, px, py, type, false)
        {
            Obj = obj
        };
        var newArr = new ChessManager.Chess[oldArr.Length + 1];
        for (int i = 0; i < oldArr.Length; i++) newArr[i] = oldArr[i];
        newArr[newId] = chess;
        ChessManager.ChessArray = newArr;
        nextExtraId++;

        // 新棋子进入部署 CD（灰→亮）
        pieceCdStart[newId] = Time.time;
        pieceCdUntil[newId] = Time.time + RTConfig.RedeployMoveCd;
    }

    /// <summary>
    /// 在落点生成一枚新的黑方棋子（AI 部署用，与 SpawnRedPiece 镜像）：
    /// 黑方预制体实例化（tag=黑棋）→ ChessArray 动态扩容（id 32+）→
    /// 部署 CD（灰→亮渐变动画，期间不可选中）。
    /// </summary>
    private void SpawnBlackPiece(ChessManager.Chess.ChessType type, int tx, int ty)
    {
        GameObject prefab = type switch
        {
            ChessManager.Chess.ChessType.车 => cm.黑车,
            ChessManager.Chess.ChessType.马 => cm.黑马,
            ChessManager.Chess.ChessType.炮 => cm.黑炮,
            ChessManager.Chess.ChessType.象 => cm.黑象,
            ChessManager.Chess.ChessType.士 => cm.黑士,
            ChessManager.Chess.ChessType.卒 => cm.黑卒,
            _ => null,
        };
        if (prefab == null)
        {
            Debug.LogError("[RT] 找不到黑方棋子预制体，无法部署");
            return;
        }

        GameObject obj = Instantiate(prefab);
        obj.transform.SetParent(ChessBoardTransform, false);
        obj.transform.localScale = new Vector3(0.5f, 0.5f, 1f);
        obj.tag = "黑棋";
        // ★与 ChessManager.Init 同款：排序层级 1，保证在棋盘图层之上
        var srNew = obj.GetComponentInChildren<SpriteRenderer>();
        if (srNew != null) srNew.sortingOrder = 1;

        float px = ToolManager.ChangeBackX(tx);
        float py = ToolManager.ChangeBackY(ty);
        obj.transform.position = ChessBoardTransform.TransformPoint(new Vector3(px, py, -2f));

        ChessManager.Chess[] oldArr = ChessManager.ChessArray;
        int newId = oldArr.Length;
        var chess = new ChessManager.Chess(newId, false, px, py, type, false)
        {
            Obj = obj
        };
        var newArr = new ChessManager.Chess[oldArr.Length + 1];
        for (int i = 0; i < oldArr.Length; i++) newArr[i] = oldArr[i];
        newArr[newId] = chess;
        ChessManager.ChessArray = newArr;
        nextExtraId++;

        // 新棋子进入部署 CD（灰→亮）
        pieceCdStart[newId] = Time.time;
        pieceCdUntil[newId] = Time.time + RTConfig.RedeployMoveCd;
    }

    // ════════════════════════════════════════════════════════════════
    //  ★EX 人机（2026-11-28）：黑方 AI 的两个执行入口，规则/表现与玩家路径一致
    // ════════════════════════════════════════════════════════════════

    /// <summary>
    /// 黑方 AI 走子入口（RTAIPlayer 调用）——薄封装到通用 ExecuteMove。
    /// </summary>
    public bool ExecuteAIMove(int fromId, int victimId, int toLogX, int toLogY)
    {
        return ExecuteMove(fromId, victimId, toLogX, toLogY, false, "AI");
    }

    /// <summary>
    /// ★2026-11-30 通用走子执行入口（AI / 联机动作共用）。与玩家点击路径同一套规则与表现：
    /// RTMoveGen 合法性 → 扣军饷 → 走子CD（吃子加成）→ 护驾判定 →
    /// 移动动画（复用 AllowMove 阶段）→ 动画结束自动隐藏被吃子/结算/将军音效。
    /// fromRed = 动作归属方（false=黑方AI或联机黑方；true=联机红方）。
    /// 返回 true = 已受理（走子或护驾攻击取消）；false = 校验失败（调用方可静默丢弃）。
    /// </summary>
    public bool ExecuteMove(int fromId, int victimId, int toLogX, int toLogY, bool fromRed, string logTag = "NET")
    {
        if (gameOver || AllowMove) return false;
        if (fromId < 0 || fromId >= ChessManager.ChessArray.Length) return false;

        ChessManager.Chess mover = ChessManager.ChessArray[fromId];
        if (mover == null || mover.Is_Dead || mover.Is_Red != fromRed) return false;

        // 走子 CD（同类每方共用）与军饷
        if (TypeCdRemaining(fromRed, mover.Type) > 0f) return false;
        float cost = RTConfig.CostOf(mover.Type);
        float pool = fromRed ? redRes : blackRes;
        if (pool < cost) return false;

        // 以棋盘为准重算目标格上的棋子（调用方传入的 victimId 仅作参考）
        victimId = FindAliveAt(toLogX, toLogY);
        if (victimId != -1 && ChessManager.ChessArray[victimId].Is_Red == fromRed) return false;  // 目标格是己方棋子 = 非法

        // 走法合法性（RT 规则：无送将预检，允许弃将，吃将即胜）
        float localX = ToolManager.ChangeBackX(toLogX);
        float localY = ToolManager.ChangeBackY(toLogY);
        if (!RTMoveGen.CheckMoveRules(fromId, localX, localY, victimId)) return false;

        // 扣军饷（护驾攻击也照常计费、不退款）
        if (fromRed) redRes -= cost; else blackRes -= cost;
        if (ui != null) ui.UpdateRes(redRes, blackRes);

        // 护驾判定：吃将时守方有活仕 → 最近仕与来犯者同归于尽，将帅存活（不进CD、不播动画）
        if (victimId != -1 &&
            ChessManager.ChessArray[victimId].Type == ChessManager.Chess.ChessType.帅)
        {
            int guardId = FindNearestLiveAdvisor(!fromRed, ChessManager.ChessArray[victimId]);
            if (guardId != -1)
            {
                // ★2026-11-30 规则：护驾同归于尽——最近的仕与来犯者一起阵亡，将帅存活
                ChessManager.Chess guard = ChessManager.ChessArray[guardId];
                guard.Is_Dead = true;
                if (guard.Obj != null) guard.Obj.SetActive(false);
                mover.Is_Dead = true;
                if (mover.Obj != null) mover.Obj.SetActive(false);
                if (ui != null) ui.ShowMessage("护驾！仕与来犯者同归于尽");
                AudioManager.PlaySfx("capture");
                Debug.Log($"[RT][{logTag}] {(fromRed ? "红" : "黑")}方攻帅被护驾拦截（仕 id{guardId} 与来犯者同归于尽）");
                return true;
            }
        }

        // 走子 CD：吃子攻方加成（车/炮 1.5s，其余 0.8s）
        float extra = victimId != -1 &&
                      (mover.Type == ChessManager.Chess.ChessType.车 ||
                       mover.Type == ChessManager.Chess.ChessType.炮)
                      ? RTConfig.CaptureExtraCdHeavy : RTConfig.CaptureExtraCd;
        SetTypeCd(fromRed, mover.Type, RTConfig.CdOf(mover.Type) + extra);

        // 标记死亡（动画结束后由 AllowMove 阶段统一隐藏）
        if (victimId != -1)
        {
            ChessManager.ChessArray[victimId].Is_Dead = true;
            pendingCaptureID = victimId;

            // 玩家恰好选中了被吃的棋子 → 先取消选中，避免悬空引用
            if (SelectedID == victimId)
            {
                SelectedID = -1;
                选择棋子实例.SetActive(false);
            }
        }

        // 表现对象缺失时直接落子（理论上不发生：初始化与部署都会赋 Obj）
        if (mover.Obj == null)
        {
            mover.Vec_X = ToolManager.ChangeBackX(toLogX);
            mover.Vec_Y = ToolManager.ChangeBackY(toLogY);
            if (victimId != -1 && ChessManager.ChessArray[victimId].Obj != null)
                ChessManager.ChessArray[victimId].Obj.SetActive(false);
            AudioManager.PlaySfx(victimId != -1 ? "capture" : "move");
            CheckGameOver();
            if (!gameOver) PlayCheckSoundIfCheck(fromRed);
            return true;
        }

        // 启动移动动画（复用玩家的 AllowMove 阶段，坐标换算与玩家路径一致）
        float centeredX = ToolManager.ChangeBackX(toLogX);
        float centeredY = ToolManager.ChangeBackY(toLogY);
        LocalTargetPos = new Vector3(centeredX, centeredY, 0);
        ClickPosition = ChessBoardTransform.TransformPoint(new Vector3(centeredX, centeredY, -2f));
        SelectedChessObj = mover.Obj;
        SelectedID1 = fromId;
        AllowMove = true;

        Debug.Log($"[RT][{logTag}] {(fromRed ? "红" : "黑")}方{mover.Type}(id{fromId}) " +
                  $"({ToolManager.ChangeToLineX(mover.Vec_X)},{ToolManager.ChangeToLineY(mover.Vec_Y)})" +
                  $" → ({toLogX},{toLogY}){(victimId != -1 ? " 吃子" : "")}");
        return true;
    }

    /// <summary>找目标格上存活的棋子（无论颜色），没有返回 -1。</summary>
    private int FindAliveAt(int logX, int logY)
    {
        for (int i = 0; i < ChessManager.ChessArray.Length; i++)
        {
            ChessManager.Chess c = ChessManager.ChessArray[i];
            if (c == null || c.Is_Dead) continue;
            if (ToolManager.ChangeToLineX(c.Vec_X) == logX &&
                ToolManager.ChangeToLineY(c.Vec_Y) == logY)
                return i;
        }
        return -1;
    }

    /// <summary>黑方 AI 部署入口（RTAIPlayer 调用）——薄封装到通用 ExecuteDeploy。</summary>
    public bool AIDeployAt(int cardIndex, int tx, int ty)
    {
        return ExecuteDeploy(cardIndex, tx, ty, false, "AI");
    }

    /// <summary>
    /// ★2026-11-30 通用部署执行入口（AI / 联机动作共用）。与红方 TryDeployAtScreen 同规则：
    /// 阶段 1~3 / 该方卡槽 CD / 军饷（入口门槛 RedeployCost + 实际费用 CostOf）/
    /// 己方半场空格（红行0~4，黑行5~9）（2026-11-30 起车/马/炮不限产）。
    /// 返回 true = 部署成功；false = 校验失败（调用方可静默丢弃）。
    /// </summary>
    public bool ExecuteDeploy(int cardIndex, int tx, int ty, bool fromRed, string logTag = "NET")
    {
        float[] cardCds = fromRed ? cardCdUntil : blackCardCdUntil;
        if (gameOver || cardIndex < 0 || cardIndex >= cardCds.Length) return false;

        // 阶段限制：双方一致（部署解锁期~CD减缓期可部署，15 分钟禁止）
        if (currentPhase < 1 || currentPhase >= 4) return false;
        if (Time.time < cardCds[cardIndex]) return false;

        ChessManager.Chess.ChessType deployType = RTUI.CardTypes[cardIndex];

        // 军饷：入口门槛 RedeployCost + 实际费用 CostOf（★2026-11-30 起车/马/炮不限产）
        float cost = RTConfig.CostOf(deployType);
        float pool = fromRed ? redRes : blackRes;
        if (pool < RTConfig.RedeployCost || pool < cost) return false;

        // 落点：己方半场空格（红方行 0~4，黑方行 5~9）
        bool inOwnHalf = fromRed ? (ty >= 0 && ty <= 4) : (ty >= 5 && ty <= 9);
        if (tx < 0 || tx > 8 || !inOwnHalf) return false;
        if (ToolManager.GetChessId(tx, ty) != -1) return false;

        if (fromRed) redRes -= cost; else blackRes -= cost;
        if (ui != null) ui.UpdateRes(redRes, blackRes);
        if (fromRed) SpawnRedPiece(deployType, tx, ty);
        else SpawnBlackPiece(deployType, tx, ty);

        cardCds[cardIndex] = Time.time + CardDeployCd();

        AudioManager.PlaySfx("join");
        if (ui != null) ui.ShowMessage((fromRed ? "" : "黑方") + "部署了" + deployType + "（-" + cost + " 军饷）");
        Debug.Log($"[RT][{logTag}] 部署: 新{deployType}(id{nextExtraId - 1}) → ({tx},{ty})，扣{(fromRed ? "红" : "黑")}饷 {cost}");
        return true;
    }

    // ════════════════════════════════════════════════════════════════
    //  ★EX 联机（2026-11-30）：网络消息处理（回调已在 GameFace 主线程队列里执行）
    // ════════════════════════════════════════════════════════════════

    private void OnEXResponse(MainPack pack)
    {
        switch (pack.Actioncode)
        {
            case ActionCode.Exsync: OnEXSync(pack.Exsyncpack); break;
            case ActionCode.Exbegin: OnEXBegin(pack.Exbeginpack); break;
            case ActionCode.Exaction: OnEXAction(pack.Exactionpack); break;
            case ActionCode.Exend: OnEXEnd(pack.Expendpack); break;
            case ActionCode.GameOver: OnNetGameOver(pack.Gameoverpack); break;   // 对手断线判负（复用经典通道）
        }
    }

    /// <summary>SNTP式探测回包：offset = t1 − (t0+t3)/2，取 RTT 最小的一次作为最优估计</summary>
    private void OnEXSync(EXSyncPack p)
    {
        if (p == null || netBeginReceived) return;
        long t3 = System.DateTime.Now.Ticks;
        long rtt = t3 - p.ClientSendTicks;
        if (rtt < 0) rtt = 0;
        long offset = p.ServerRecvTicks - (p.ClientSendTicks + rtt / 2);
        syncProbesDone++;
        if (rtt < bestProbeRtt)
        {
            bestProbeRtt = rtt;
            syncOffsetTicks = offset;
        }
        Debug.Log($"[RT][NET] 时间探测#{syncProbesDone}: RTT={rtt / 10000.0:F1}ms, offset={offset / 10000.0:F1}ms（采用最优 {syncOffsetTicks / 10000.0:F1}ms）");
    }

    /// <summary>开局对表：把 T0 换算到本地时钟，gameStartTime 指向未来 → 倒计时自动冻结输入/军饷/阶段</summary>
    private void OnEXBegin(EXBeginPack p)
    {
        if (p == null || netBeginReceived) return;
        netBeginReceived = true;
        netStartTicks = p.StartTicks;
        double waitSeconds = (p.StartTicks - (System.DateTime.Now.Ticks + syncOffsetTicks)) / 1e7;
        if (waitSeconds < 0) waitSeconds = 0;
        gameStartTime = Time.time + (float)waitSeconds;
        Debug.Log($"[RT][NET] EX开局对表完成: {waitSeconds:F1}s 后解冻");
        if (ui != null) ui.ShowMessage("对局即将开始...");
    }

    /// <summary>动作定序接收：按 seq 顺序执行，乱序进缓存，非法动作静默丢弃</summary>
    private void OnEXAction(EXActionPack a)
    {
        if (a == null) return;
        if (a.Seq != nextActionSeq)
        {
            if (a.Seq > nextActionSeq) pendingActions[a.Seq] = a;   // 乱序：缓存等缺口
            return;                                                  // 重复/过期：丢弃
        }
        ApplyEXAction(a);
        nextActionSeq++;
        while (pendingActions.TryGetValue(nextActionSeq, out EXActionPack nxt))
        {
            pendingActions.Remove(nextActionSeq);
            ApplyEXAction(nxt);
            nextActionSeq++;
        }
    }

    private void ApplyEXAction(EXActionPack a)
    {
        // 本地动画播放期间先等待：远端动作必须等 AllowMove 结束后再执行，
        // 否则会被 ExecuteMove 的 AllowMove 门控拒绝 → 动作丢失 → 两端不同步
        if (AllowMove)
        {
            StartCoroutine(ApplyEXActionWhenFree(a));
            return;
        }
        ApplyEXActionNow(a);
    }

    private IEnumerator ApplyEXActionWhenFree(EXActionPack a)
    {
        float timeout = Time.time + 2f;   // 防御：动画异常卡住时 2 秒后强制执行
        while (AllowMove && Time.time < timeout) yield return null;
        ApplyEXActionNow(a);
    }

    private void ApplyEXActionNow(EXActionPack a)
    {
        bool fromRed = a.Side == 1;
        if (a.Type == 0)
        {
            if (!ExecuteMove(a.FromId, -1, a.Tx, a.Ty, fromRed, "NET"))
                Debug.LogWarning($"[RT][NET] 动作#{a.Seq} 校验未过，静默丢弃（并发冲突/状态已变）");
        }
        else
        {
            if (!ExecuteDeploy(a.Card, a.Tx, a.Ty, fromRed, "NET"))
                Debug.LogWarning($"[RT][NET] 部署#{a.Seq} 校验未过，静默丢弃");
        }
    }

    /// <summary>EX 对局结束广播：弹结算界面（死亡检查 ShowResult 内部播放胜负音效）</summary>
    private void OnEXEnd(EXEndPack p)
    {
        if (p == null || gameOver) return;
        gameOver = true;
        Debug.Log($"[RT][NET] 收到 EX 结束: winner={p.Winner} reason={p.Reason}");
        死亡检查 dc = FindObjectOfType<死亡检查>();
        if (dc != null) dc.ShowResult(p.Winner);
    }

    /// <summary>经典 GameOver 通道（对手断线/退出判负）在 EX 联机场景同样生效</summary>
    private void OnNetGameOver(GameOverPack p)
    {
        if (p == null || gameOver) return;
        gameOver = true;
        Debug.Log($"[RT][NET] 收到判负通知: winner={p.Winner} msg={p.Message}");
        死亡检查 dc = FindObjectOfType<死亡检查>();
        if (dc != null) dc.ShowResult(p.Winner);
    }

    /// <summary>进场景后先做 3 次 SNTP 式探测（取 RTT 最小者），再请求开局对表</summary>
    private IEnumerator NetSyncCoroutine()
    {
        yield return new WaitForSeconds(0.3f);   // 等连接/场景稳定
        for (int i = 0; i < 3; i++)
        {
            exRequest.SendEXSyncProbe();
            yield return new WaitForSeconds(0.15f);
        }
        yield return new WaitForSeconds(0.3f);
        exRequest.SendEXBeginRequest();
        Debug.Log($"[RT][NET] 时间同步完成（{syncProbesDone} 次探测），已请求开局对表");
    }

    // ════════════════════════════════════════════════════════════════
    //  ★2026-12-01 蓝将彩蛋：EX 开局按概率把黑方"将"换成蓝色皮肤
    //
    //  概率：RTConfig.BlueGeneralChance（先 1.0 验证效果，确认后改 0.01）
    //  资源：Assets/Resources/蓝将.png（Sprite 导入，Resources.Load 按名加载，
    //        无需 Inspector 接线；缺失时只告警、不影响对局）
    //  联机一致性：用 EXBegin 下发的 T0（netStartTicks）做随机种子——
    //        两端拿到同一个 T0 → 掷骰结果必然相同；单机/人机用本地随机。
    // ════════════════════════════════════════════════════════════════
    private IEnumerator ApplyBlueGeneralCoroutine()
    {
        // 等 ChessManager 把 32 子生成出来（最多等 2 秒，避免 Awake 顺序问题）
        float deadline = Time.time + 2f;
        ChessManager.Chess blackKing = null;
        while (Time.time < deadline)
        {
            for (int i = 0; i < ChessManager.ChessArray.Length; i++)
            {
                var c = ChessManager.ChessArray[i];
                if (c != null && c.Type == ChessManager.Chess.ChessType.帅 && !c.Is_Red && !c.Is_Dead)
                {
                    blackKing = c;
                    break;
                }
            }
            if (blackKing != null) break;
            yield return null;
        }
        if (blackKing == null)
        {
            Debug.LogWarning("[RT] 蓝将：找不到黑方将，跳过换肤");
            yield break;
        }

        // 掷骰：联机（双真人）用 T0 种子保证一致；单机/填充AI用本地随机
        float roll;
        if (IsNetwork && !NetworkFillAI && netStartTicks != 0)
        {
            int seed = (int)(netStartTicks ^ (netStartTicks >> 32));
            roll = (float)new System.Random(seed).NextDouble();
        }
        else
        {
            roll = UnityEngine.Random.value;
        }

        if (roll >= RTConfig.BlueGeneralChance)
        {
            Debug.Log($"[RT] 蓝将：未命中（roll={roll:F4} ≥ {RTConfig.BlueGeneralChance}）");
            yield break;
        }

        Sprite blue = Resources.Load<Sprite>("蓝将");
        if (blue == null)
        {
            Debug.LogWarning("[RT] 蓝将：Resources.Load(\"蓝将\") 失败——检查 Assets/Resources/蓝将.png 是否为 Sprite 导入");
            yield break;
        }
        SpriteRenderer sr = blackKing.Obj != null ? blackKing.Obj.GetComponentInChildren<SpriteRenderer>() : null;
        if (sr == null)
        {
            Debug.LogWarning("[RT] 蓝将：黑将的 SpriteRenderer 缺失，跳过换肤");
            yield break;
        }
        sr.sprite = blue;
        Debug.Log($"[RT] 蓝将：命中！（roll={roll:F4} < {RTConfig.BlueGeneralChance}）黑方\"将\"已替换为蓝色皮肤");
    }

    // ════════════════════════════════════════════════════════════════
    //  ★护驾（2026-11-30 规则：同归于尽）：吃将时守方还有活仕 →
    //    离将帅曼哈顿距离最近的仕与来犯者一起阵亡（同距取小 id，保证确定性）；
    //    将帅存活；仕全部阵亡后吃将才真正结算。
    // ════════════════════════════════════════════════════════════════
    private int FindNearestLiveAdvisor(bool defenderRed, ChessManager.Chess king)
    {
        int kx = ToolManager.ChangeToLineX(king.Vec_X);
        int ky = ToolManager.ChangeToLineY(king.Vec_Y);
        int best = -1, bestDist = int.MaxValue;
        for (int i = 0; i < ChessManager.ChessArray.Length; i++)
        {
            var c = ChessManager.ChessArray[i];
            if (c == null || c.Is_Dead || c.Is_Red != defenderRed || c.Type != ChessManager.Chess.ChessType.士)
                continue;
            int x = ToolManager.ChangeToLineX(c.Vec_X);
            int y = ToolManager.ChangeToLineY(c.Vec_Y);
            if (x < 0 || x > 8 || y < 0 || y > 9) continue;
            int d = Mathf.Abs(x - kx) + Mathf.Abs(y - ky);
            if (d < bestDist || (d == bestDist && best != -1 && i < best))
            {
                bestDist = d;
                best = i;
            }
        }
        return best;
    }

    // ════════════════════════════════════════════════════════════════
    //  正计时 + 阶段提示（基于原版多人倒计时改造：无滑条、改为正计时）
    //  阶段时间点取自 RTConfig，与 EX 设计的阶段划分一致。
    //  文本更新委托给 RTUI（★2026-11-21 UI 逻辑收编进 RTUI）。
    // ════════════════════════════════════════════════════════════════
    private void UpdatePhaseUI(bool force)
    {
        // ★联机：对表完成（EXBegin 到达）前，计时/阶段保持初始显示
        if (!NetPlayable)
        {
            if (ui != null)
            {
                ui.UpdateTimer(0);
                ui.UpdatePhase(0);
            }
            return;
        }

        float elapsed = Time.time - gameStartTime;

        // 阶段判定
        int phase;
        if (elapsed >= RTConfig.TimeLimit) phase = 5;       // 20min 材料结算
        else if (elapsed >= RTConfig.T4Start) phase = 4;    // 15min 禁止部署
        else if (elapsed >= RTConfig.T3Start) phase = 3;    // 10min 部署CD减缓
        else if (elapsed >= RTConfig.T2Start) phase = 2;    // 5min 加速资源
        else if (elapsed >= RTConfig.T1Start) phase = 1;    // 45s 部署解锁
        else phase = 0;                                     // 开局
        currentPhase = phase;

        // 阶段提示：进入新阶段时通知 RTUI
        if (phase != lastPhase || force)
        {
            bool entered = lastPhase >= 0 && phase > lastPhase;
            lastPhase = phase;
            if (ui != null) ui.UpdatePhase(phase);
            if (entered) AudioManager.PlaySfx("join");   // 进入新阶段提示音
        }

        // 正计时（每秒刷新一次，避免每帧字符串 GC）+ 军饷显示推送
        int sec = Mathf.FloorToInt(elapsed);
        if (sec != lastShownSecond || force)
        {
            lastShownSecond = sec;
            if (ui != null)
            {
                ui.UpdateTimer(sec);
                ui.UpdateRes(redRes, blackRes);
            }
        }
    }

    // ════════════════════════════════════════════════════════════════
    //  胜负结算（与 选择象棋.CheckGameOver 相同：将帅被吃即结束）
    // ════════════════════════════════════════════════════════════════
    private void CheckGameOver()
    {
        if (gameOver) return;

        int redKingId = -1, blackKingId = -1;
        for (int i = 0; i < ChessManager.ChessArray.Length; i++)
        {
            if (ChessManager.ChessArray[i] == null) continue;
            if (ChessManager.ChessArray[i].Type == ChessManager.Chess.ChessType.帅)
            {
                if (ChessManager.ChessArray[i].Is_Red) redKingId = i;
                else blackKingId = i;
            }
        }

        if (redKingId != -1 && ChessManager.ChessArray[redKingId].Is_Dead)
            TriggerGameOver(2, 1, "红帅被吃");
        else if (blackKingId != -1 && ChessManager.ChessArray[blackKingId].Is_Dead)
            TriggerGameOver(1, 1, "黑将被吃");
    }

    private void TriggerGameOver(int winner, int reason, string msg)
    {
        if (gameOver) return;
        gameOver = true;
        Debug.Log($"[RT] 游戏结束: winner={winner}, reason={reason}, msg={msg}");

        // ★联机：上报 Exend（服务端广播双方+落库）。本机结算界面由死亡检查
        //   按将帅死亡自行弹出，不再本地 ShowResult，避免双方各弹一次。
        if (IsNetwork)
        {
            exRequest?.SendEXEnd(winner, 0);   // reason: 0=吃将
            return;
        }

        // 单机/人机：交给死亡检查处理结算界面（ShowResult 内部播放胜负音效）
        死亡检查 dc = FindObjectOfType<死亡检查>();
        if (dc != null) dc.ShowResult(winner);
    }

    // ════════════════════════════════════════════════════════════════
    //  将军提示音（与 选择象棋.PlayCheckSoundIfCheck 相同，纯音效不影响规则）
    // ════════════════════════════════════════════════════════════════
    private void PlayCheckSoundIfCheck(bool moverIsRed)
    {
        // 1. 找对方的将/帅
        ChessManager.Chess enemyKing = null;
        for (int i = 0; i < ChessManager.ChessArray.Length; i++)
        {
            var c = ChessManager.ChessArray[i];
            if (c != null && !c.Is_Dead && c.Is_Red != moverIsRed &&
                c.Type == ChessManager.Chess.ChessType.帅)
            {
                enemyKing = c;
                break;
            }
        }
        if (enemyKing == null) return;   // 对方王已没了=游戏结束，不响

        // 2. 对方王的逻辑坐标（规则检测用逻辑坐标，注意参数顺序是 Y 在前）
        int kingLogX = ToolManager.ChangeToLineX(enemyKing.Vec_X);
        int kingLogY = ToolManager.ChangeToLineY(enemyKing.Vec_Y);

        // 3. 遍历走棋方的车马炮卒
        for (int i = 0; i < ChessManager.ChessArray.Length; i++)
        {
            var c = ChessManager.ChessArray[i];
            if (c == null || c.Is_Dead || c.Is_Red != moverIsRed) continue;

            bool canAttack = false;
            switch (c.Type)
            {
                case ChessManager.Chess.ChessType.车:
                    canAttack = 规则检测.车(c.Id, kingLogY, kingLogX, enemyKing.Id); break;
                case ChessManager.Chess.ChessType.马:
                    canAttack = 规则检测.马(c.Id, kingLogY, kingLogX, enemyKing.Id); break;
                case ChessManager.Chess.ChessType.炮:
                    canAttack = 规则检测.炮(c.Id, kingLogY, kingLogX, enemyKing.Id); break;
                case ChessManager.Chess.ChessType.卒:
                    canAttack = 规则检测.兵(c.Id, kingLogY, kingLogX, enemyKing.Id); break;
            }
            if (canAttack)
            {
                AudioManager.PlaySfx("check");
                return;   // 一声就够
            }
        }
    }
}
