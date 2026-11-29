using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// Lunatic难度AI - 疯狂难度（LLM + 本地搜索双引擎）
///
/// 【设计思路】
/// 1. 默认优先调用 DeepSeek LLM：把当前棋盘和“所有合法走法（带编号）”发给模型，
///    由模型选出最优走法编号；客户端只接受合法走法，不会出现 LLM 乱走。
/// 2. LLM 未配置/超时/返回非法编号 → 自动回退到本地引擎：
///    本地：开局库 + 战术模式检测 + 6 层 Minimax + Killer Move + LMR + Quiescence。
///    ★2026-11-28：AIManager 已让四个难度（Easy/Normal/Hard/Lunatic）都先走 LLM，
///    本地引擎作为共同兜底；请求带 thinking 参数开启思考模式（llm_config.json 开关）。
/// 3. API Key 只从 StreamingAssets/llm_config.json 或环境变量 DEEPSEEK_API_KEY 读取，
///    不硬编码在代码里；连续失败 2 次会暂停 LLM 60 秒，避免每步都等超时。
///
/// 【适合人群】
/// 高水平象棋玩家；LLM 提供战略理解，本地搜索保证稳定性和离线可玩。
/// </summary>
public class LunaticAI
{
    // ==================== 核心组件 ====================
    
    private ChessEvaluator evaluator;
    private System.Random random;
    private TranspositionTable transpositionTable;
    
    // ==================== 搜索参数 ====================
    
    private const int SEARCH_DEPTH = 6;
    private const float INFINITY = 100000f;
    private const int MAX_THINK_TIME = 7000;

    // ★方案一：Null-Move 剪枝参数
    private const int NULL_MOVE_R = 2;

    // ★方案二B：蒸馏网络分与规则分的混合权重（0=纯规则，1=纯网络）
    private const float NN_EVAL_WEIGHT = 0.35f;
    
    private System.DateTime searchStartTime;
    private bool isTimeout;
    
    // ★新增：Killer Move 表
    private AIMove[] killerMoves;


    // ==================== LLM（DeepSeek）配置 ====================
    // Lunatic 优先走 LLM；LLM 未配置/失败/超时 → 自动回退到本地搜索。
    // API Key 只从 StreamingAssets/llm_config.json 或环境变量读取，不硬编码。
    public bool UseLLM { get; private set; }
    private LLMConfigData llmConfig;
    private int consecutiveLLMFailures = 0;
    private DateTime llmDisabledUntil = DateTime.MinValue;
    private bool CanUseLLM => UseLLM && DateTime.Now >= llmDisabledUntil;

    // ★新增：LMR 参数
    private const int LMR_THRESHOLD = 4;
    private const int LMR_REDUCTION = 1;
    
    // ==================== 开局库 ====================
    // 黑方经典开局：飞相局 + 屏风马
    // 每个条目：[回合] = (fromChessId, toLogX, toLogY)
    // 棋子ID参考ChessManager初始化：16-19为黑车马炮象
    
    /// <summary>
    /// 开局库：前4回合的黑方走法
    /// key = 走法序号(0=第一回合), value = (棋子ID, 目标X, 目标Y)
    /// 如果开局库匹配失败，回退到Minimax搜索
    /// </summary>
    private static readonly (int pieceId, int toX, int toY)[] OpeningBook = new (int, int, int)[]
    {
        // 第1回合：炮二平五（黑方：炮8平5，左炮移到中路）
        // 黑方左炮初始位置约在 (1, 2)，目标 (4, 2) —— 实际坐标按项目布局调整
        (19, 4, 2),   // 黑方左炮 → 中路
        // 第2回合：马2进3（右马跳起）
        (21, 4, 0),   // 黑方右马 → 跳起位置
        // 第3回合：马8进9（左马跳起，屏风马）
        (22, 4, 4),   // 黑方左马 → 跳起位置
        // 第4回合：车9平8（左车移到边路）
        (16, 0, 0),   // 黑方左车 → 边路
    };
    
    /// <summary>
    /// 当前回合数（用于判断是否在开局阶段）
    /// </summary>
    private int moveCount = 0;
    
    // ==================== 棋子价值表 ====================
    
    private static readonly Dictionary<ChessManager.Chess.ChessType, int> PieceValues = 
        new Dictionary<ChessManager.Chess.ChessType, int>
    {
        { ChessManager.Chess.ChessType.帅, 10000 },
        { ChessManager.Chess.ChessType.车, 1000 },
        { ChessManager.Chess.ChessType.炮, 500 },
        { ChessManager.Chess.ChessType.马, 450 },
        { ChessManager.Chess.ChessType.象, 200 },
        { ChessManager.Chess.ChessType.士, 200 },
        { ChessManager.Chess.ChessType.卒, 100 }
    };
    
    // ==================== 位置价值表（比HardAI更激进）====================
    
    private static readonly int[,] RookPositionTable = new int[,]
    {
        {  15,  15,  20,  25,  30,  25,  20,  15,  15 },
        {  20,  25,  30,  35,  40,  35,  30,  25,  20 },
        {  25,  30,  35,  40,  45,  40,  35,  30,  25 },
        {  30,  35,  40,  45,  50,  45,  40,  35,  30 },
        {  30,  35,  40,  45,  50,  45,  40,  35,  30 },
        {  30,  35,  40,  45,  50,  45,  40,  35,  30 },
        {  25,  30,  35,  40,  45,  40,  35,  30,  25 },
        {  20,  25,  30,  35,  40,  35,  30,  25,  20 },
        {  15,  20,  25,  30,  35,  30,  25,  20,  15 },
        {  10,  15,  20,  25,  30,  25,  20,  15,  10 }
    };
    
    private static readonly int[,] KnightPositionTable = new int[,]
    {
        { -70, -60, -50, -40, -40, -40, -50, -60, -70 },
        { -60, -40, -20, -10,   0, -10, -20, -40, -60 },
        { -50, -20,   0,  15,  25,  15,   0, -20, -50 },
        { -40, -10,  15,  30,  40,  30,  15, -10, -40 },
        { -40,   0,  25,  40,  50,  40,  25,   0, -40 },
        { -40,   0,  25,  40,  50,  40,  25,   0, -40 },
        { -40, -10,  15,  30,  40,  30,  15, -10, -40 },
        { -50, -20,   0,  15,  25,  15,   0, -20, -50 },
        { -60, -40, -20, -10,   0, -10, -20, -40, -60 },
        { -70, -60, -50, -40, -40, -40, -50, -60, -70 }
    };
    
    // ★修复：原版炮位置表过于平均，改为有起伏的版本
    private static readonly int[,] CannonPositionTable = new int[,]
    {
        {  6,  4,  0, -10, -12, -10,  0,  4,  6 },
        {  2,  2,  0,  -4,  -5,  -4,  0,  2,  2 },
        {  2,  2,  0, -10,  -8, -10,  0,  2,  2 },
        {  0,  1,  2,  -4,  -5,  -4,  2,  1,  0 },
        {  0,  0,  0,   0,   0,   0,  0,  0,  0 },
        { -2,  0,  4,  10,  12,  10,  4,  0, -2 },
        {  0,  0,  0,   0,   0,   0,  0,  0,  0 },
        {  2,  2,  0,  -4,  -5,  -4,  0,  2,  2 },
        { 18, 20, 27,  30,  30,  30, 27, 20, 18 },
        {  6,  4,  0, -10, -12, -10,  0,  4,  6 }
    };
    
    private static readonly int[,] PawnPositionTable = new int[,]
    {
        {   0,   0,   0,   0,   0,   0,   0,   0,   0 },
        { 120, 120, 140, 150, 160, 150, 140, 120, 120 },
        { 120, 120, 140, 150, 160, 150, 140, 120, 120 },
        { 100, 120, 140, 140, 140, 140, 140, 120, 100 },
        {  90,  90,  90,  90,  90,  90,  90,  90,  90 },
        {   0,   0,   0,   0,   0,   0,   0,   0,   0 },
        {   0,   0,   0,   0,   0,   0,   0,   0,   0 },
        {   0,   0,   0,   0,   0,   0,   0,   0,   0 },
        {   0,   0,   0,   0,   0,   0,   0,   0,   0 },
        {   0,   0,   0,   0,   0,   0,   0,   0,   0 }
    };
    
    // ==================== 构造函数 ====================
    
    public LunaticAI()
    {
        evaluator = new ChessEvaluator();
        random = new System.Random();
        transpositionTable = new TranspositionTable();

        llmConfig = LLMConfig.Load();
        UseLLM = llmConfig != null && llmConfig.enabled && !string.IsNullOrEmpty(llmConfig.apiKey);

        if (UseLLM)
        {
            Debug.Log($"[LunaticAI] LLM 已启用: model={llmConfig.model}, thinking={llmConfig.thinkingEnabled}, timeout={llmConfig.timeoutSeconds}s, url={llmConfig.apiUrl}");
        }
        else
        {
            Debug.Log("[LunaticAI] LLM 未启用（配置缺失/关闭），使用本地搜索；搜索深度: " + SEARCH_DEPTH);
        }
    }

    // ════════════════════════════════════════════════════════════════
    //  LLM 选步（协程由 AIManager 启动）
    // ════════════════════════════════════════════════════════════════

    /// <summary>
    /// 请求 LLM 选一步。成功时通过 onDone 返回合法走法；失败/超时返回 AIMove.Empty，
    /// 由 AIManager 回退到本地搜索。
    /// </summary>
    public IEnumerator GetBestMoveLLMCoroutine(Action<AIMove> onDone)
    {
        if (!CanUseLLM)
        {
            onDone?.Invoke(AIMove.Empty);
            yield break;
        }

        // 把全部合法走法交给 LLM；选完后用本地静态评分做一次“防送子”检查。
        List<AIMove> legalMoves = evaluator.GenerateAllLegalMoves(forBlack: true);
        if (legalMoves.Count == 0)
        {
            onDone?.Invoke(AIMove.Empty);
            yield break;
        }

        string prompt = BuildLLMPrompt(legalMoves);
        string requestJson = BuildChatRequestJson(prompt);

        using (UnityWebRequest request = new UnityWebRequest(llmConfig.apiUrl, "POST"))
        {
            byte[] body = Encoding.UTF8.GetBytes(requestJson);
            request.uploadHandler = new UploadHandlerRaw(body);
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
            request.SetRequestHeader("Authorization", "Bearer " + llmConfig.apiKey);
            request.timeout = Mathf.Max(5, llmConfig.timeoutSeconds);

            Debug.Log($"[LunaticAI] 请求 LLM 选步（合法走法 {legalMoves.Count} 个，超时 {request.timeout}s，思考模式={llmConfig.thinkingEnabled}）...");
            yield return request.SendWebRequest();

            if (request.result != UnityWebRequest.Result.Success)
            {
                Debug.LogWarning($"[LunaticAI] LLM 请求失败: {request.result} / {request.error}");
                OnLLMFailure();
                onDone?.Invoke(AIMove.Empty);
                yield break;
            }

            string responseText = request.downloadHandler.text;
            string content = ExtractContent(responseText);

            // ★方案五：LLM 返回 3 个候选（按优先级排序），逐个过本地安全检查，取第一个通过者。
            List<int> candidates = ParseChoiceIndices(content);
            if (candidates.Count == 0)
            {
                Debug.LogWarning($"[LunaticAI] LLM 返回无法解析: '{Truncate(content, 120)}'");
                OnLLMFailure();
                onDone?.Invoke(AIMove.Empty);
                yield break;
            }

            // 一次算好所有合法走法的静态分（候选共享，避免重复模拟）
            float bestQuick = float.MinValue;
            foreach (AIMove m in legalMoves)
            {
                float s = QuickStaticScore(m);
                if (s > bestQuick) bestQuick = s;
            }

            AIMove chosen = AIMove.Empty;
            int chosenIndex = -1;

            foreach (int index in candidates)
            {
                if (index < 1 || index > legalMoves.Count) continue;
                AIMove move = legalMoves[index - 1];

                // 检查1：静态分不能明显低于最佳走法（防明显丢子/丢位置）
                float llmScore = QuickStaticScore(move);
                if (llmScore < bestQuick - 120f)
                {
                    Debug.LogWarning($"[LunaticAI] 候选 {index} 静态分过低（{llmScore:F0} < {bestQuick:F0}-120），跳过");
                    continue;
                }

                // 检查2：对手下一步能否白吃回更大价值（防送车/炮/马入口）
                float oppBest = OpponentBestCapture(move);
                float myGain = 0f;
                if (move.CaptureId >= 0 && move.CaptureId < ChessManager.ChessArray.Length)
                {
                    ChessManager.Chess captured = ChessManager.ChessArray[move.CaptureId];
                    if (captured != null) myGain = GetPieceValue(captured.Type);
                }
                if (oppBest > myGain + 100f)
                {
                    Debug.LogWarning($"[LunaticAI] 候选 {index} 会被对手吃回更大价值（{oppBest:F0} > {myGain:F0}+100），跳过");
                    continue;
                }

                chosen = move;
                chosenIndex = index;
                break;
            }

            if (!chosen.IsValid)
            {
                // 全部候选被否决 → 交给 AIManager 在线程池跑本地搜索兜底
                Debug.LogWarning("[LunaticAI] LLM 全部候选未通过本地安全检查，回退本地搜索");
                onDone?.Invoke(AIMove.Empty);
                yield break;
            }

            consecutiveLLMFailures = 0;
            Debug.Log($"[LunaticAI] LLM 选择第 {chosenIndex} 步（候选 {string.Join(",", candidates)}）: 棋子{chosen.FromChessId} " +
                      $"({chosen.FromLogX},{chosen.FromLogY})->({chosen.ToLogX},{chosen.ToLogY})，" +
                      $"回复='{Truncate(content, 40)}'");
            onDone?.Invoke(chosen);
        }
    }

    private string BuildChatRequestJson(string prompt)
    {
        string model = string.IsNullOrEmpty(llmConfig.model) ? "deepseek-chat" : llmConfig.model;
        ChatMessage[] messages =
        {
            new ChatMessage { role = "system", content = "你是中国象棋高水平棋手，只输出整数编号，不要解释。" },
            new ChatMessage { role = "user", content = prompt }
        };

        // ★2026-11-28 思考模式：带 thinking 参数请求。
        //   1. 思考模式不支持 temperature/presence_penalty/frequency_penalty（API 静默忽略）；
        //   2. max_tokens 是否计入推理 token 官方未明确，为避免推理被 20 token 截断，
        //      思考路径不传 max_tokens，用 API 思考模式默认的 64K 生成预算。
        if (llmConfig.thinkingEnabled)
        {
            ChatRequestThinking reqT = new ChatRequestThinking
            {
                model = model,
                messages = messages,
                stream = false,
                thinking = new ThinkingConfig { type = "enabled" }
            };
            return JsonUtility.ToJson(reqT);
        }

        ChatRequest req = new ChatRequest
        {
            model = model,
            messages = messages,
            temperature = llmConfig.temperature,
            max_tokens = 20,   // ★方案五：要输出 3 个候选编号
            stream = false
        };
        return JsonUtility.ToJson(req);
    }

    private string BuildLLMPrompt(List<AIMove> moves)
    {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("你是中国象棋高水平棋手，执黑方，目标战胜红方。");
        sb.AppendLine(BuildBoardText());
        sb.AppendLine("黑方当前所有合法走法（编号从 1 开始）：");
        for (int i = 0; i < moves.Count; i++)
            sb.AppendLine(DescribeMove(i + 1, moves[i]));
        sb.AppendLine("请从上面的合法走法中按优先级从高到低选出最优的 3 个走法。优先考虑：将军、吃子、保护将、控制中路、避免送子。");
        sb.AppendLine("只回复 3 个编号，用英文逗号分隔（例如 3,17,5），不要解释，不要输出其他文字。");
        return sb.ToString();
    }

    /// <summary>模拟一步后做一次快速静态评估（从黑方视角），用于 LLM 防送子检查。</summary>
    private float QuickStaticScore(AIMove move)
    {
        SimulateMove(move, out float oldVecX, out float oldVecY, out bool wasDead);
        float score = EvaluateBoard(true);
        UndoMove(move, oldVecX, oldVecY, wasDead);
        return score;
    }

    /// <summary>
    /// 模拟 LLM 走完后，红方一步内能吃掉的最大黑子价值。
    /// 用于防止 LLM 把车/炮/马直接送到对方口里。
    /// </summary>
    private float OpponentBestCapture(AIMove move)
    {
        SimulateMove(move, out float oldVecX, out float oldVecY, out bool wasDead);

        float best = 0f;
        List<AIMove> replies = evaluator.GenerateAllLegalMoves(forBlack: false);
        foreach (AIMove reply in replies)
        {
            if (reply.CaptureId < 0 || reply.CaptureId >= ChessManager.ChessArray.Length) continue;
            ChessManager.Chess captured = ChessManager.ChessArray[reply.CaptureId];
            if (captured != null)
            {
                float value = GetPieceValue(captured.Type);
                if (value > best) best = value;
            }
        }

        UndoMove(move, oldVecX, oldVecY, wasDead);
        return best;
    }

    /// <summary>把当前棋盘画成 9 列 x 10 行的文本（行 9 在上、行 0 在下）。</summary>
    private string BuildBoardText()
    {
        string[,] grid = new string[10, 9];
        for (int y = 0; y < 10; y++)
            for (int x = 0; x < 9; x++)
                grid[y, x] = ".";

        for (int i = 0; i < ChessManager.ChessArray.Length; i++)
        {
            ChessManager.Chess chess = ChessManager.ChessArray[i];
            if (chess == null || chess.Is_Dead) continue;

            int x = ToolManager.ChangeToLineX(chess.Vec_X);
            int y = ToolManager.ChangeToLineY(chess.Vec_Y);
            if (x < 0 || x > 8 || y < 0 || y > 9) continue;
            grid[y, x] = PieceName(chess);
        }

        StringBuilder sb = new StringBuilder();
        sb.AppendLine("棋盘（行 9 在上、行 0 在下；列 0 在左、列 8 在右）：");
        for (int y = 9; y >= 0; y--)
        {
            sb.Append("行").Append(y).Append(": ");
            for (int x = 0; x < 9; x++)
                sb.Append(grid[y, x]).Append(' ');
            sb.AppendLine();
        }
        sb.AppendLine("红方：车马相仕帅炮兵；黑方：车马象士将炮卒。");
        sb.AppendLine("当前轮到黑方走棋。");
        return sb.ToString();
    }

    private string DescribeMove(int index, AIMove m)
    {
        string piece = "?";
        if (m.FromChessId >= 0 && m.FromChessId < ChessManager.ChessArray.Length)
            piece = PieceName(ChessManager.ChessArray[m.FromChessId]);

        string capture = "";
        if (m.CaptureId >= 0 && m.CaptureId < ChessManager.ChessArray.Length)
        {
            ChessManager.Chess cap = ChessManager.ChessArray[m.CaptureId];
            if (cap != null && !cap.Is_Dead)
                capture = "，吃" + PieceName(cap);
        }

        return $"{index}. {piece} ({m.FromLogX},{m.FromLogY})->({m.ToLogX},{m.ToLogY}){capture}";
    }

    private static string PieceName(ChessManager.Chess c)
    {
        if (c == null) return "?";
        switch (c.Type)
        {
            case ChessManager.Chess.ChessType.车: return "车";
            case ChessManager.Chess.ChessType.马: return "马";
            case ChessManager.Chess.ChessType.士: return "士";
            case ChessManager.Chess.ChessType.象: return c.Is_Red ? "相" : "象";
            case ChessManager.Chess.ChessType.炮: return "炮";
            case ChessManager.Chess.ChessType.帅: return c.Is_Red ? "帅" : "将";
            case ChessManager.Chess.ChessType.卒: return c.Is_Red ? "兵" : "卒";
            default: return "?";
        }
    }

    private static string ExtractContent(string responseJson)
    {
        if (string.IsNullOrEmpty(responseJson)) return "";
        try
        {
            ChatResponse resp = JsonUtility.FromJson<ChatResponse>(responseJson);
            if (resp == null) return "";
            if (resp.error != null && !string.IsNullOrEmpty(resp.error.message))
            {
                Debug.LogWarning("[LunaticAI] API 返回错误: " + resp.error.message);
                return "";
            }
            if (resp.choices != null && resp.choices.Length > 0 &&
                resp.choices[0] != null && resp.choices[0].message != null)
            {
                // ★2026-11-28 思考模式：模型思维链在 reasoning_content（与 content 平级），
                //   截断打印便于调试；最终选步仍取 content。
                if (!string.IsNullOrEmpty(resp.choices[0].message.reasoning_content))
                    Debug.Log("[LunaticAI] LLM 思考过程（截断）: " +
                              Truncate(resp.choices[0].message.reasoning_content, 200));
                return resp.choices[0].message.content ?? "";
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[LunaticAI] 解析 LLM 响应失败: " + e.Message);
        }
        return "";
    }

    private static int ParseChoiceIndex(string content)
    {
        if (string.IsNullOrEmpty(content)) return -1;
        Match m = Regex.Match(content, @"\d+");
        if (m.Success && int.TryParse(m.Value, out int index)) return index;
        return -1;
    }

    /// <summary>★方案五：解析回复里的全部编号（例如 "3,17,5" → [3,17,5]，按 LLM 给出的优先级排序）。</summary>
    private static List<int> ParseChoiceIndices(string content)
    {
        var result = new List<int>();
        if (string.IsNullOrEmpty(content)) return result;
        foreach (Match m in Regex.Matches(content, @"\d+"))
        {
            if (int.TryParse(m.Value, out int v) && v >= 1 && v <= 999)
                result.Add(v);
        }
        return result;
    }

    private void OnLLMFailure()
    {
        consecutiveLLMFailures++;
        if (consecutiveLLMFailures >= 2)
        {
            llmDisabledUntil = DateTime.Now.AddSeconds(60);
            Debug.LogWarning("[LunaticAI] LLM 连续失败，60 秒内改用本地搜索");
        }
    }

    private static string Truncate(string s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length <= max ? s : s.Substring(0, max) + "...";
    }

    // ==================== 主要接口 ====================
    
    /// <summary>
    /// 获取最佳走法
    /// </summary>
    public AIMove GetBestMove()
    {
        searchStartTime = System.DateTime.Now;
        isTimeout = false;
        transpositionTable.Clear();
        killerMoves = new AIMove[SEARCH_DEPTH + 1];
        
        // 生成所有合法走法
        List<AIMove> legalMoves = evaluator.GenerateAllLegalMoves(forBlack: true);
        
        if (legalMoves.Count == 0)
        {
            Debug.Log("[LunaticAI] 没有合法走法");
            return AIMove.Empty;
        }
        
        // ★新增：开局库查询（前4回合）
        AIMove openingMove = GetOpeningMove(legalMoves);
        if (openingMove.IsValid)
        {
            moveCount++;
            Debug.Log($"[LunaticAI] 使用开局库第{moveCount}步");
            return openingMove;
        }
        
        // 走法排序
        legalMoves = OrderMoves(legalMoves, SEARCH_DEPTH);
        
        // 迭代加深搜索
        AIMove bestMove = AIMove.Empty;
        float bestScore = -INFINITY;
        
        for (int depth = 1; depth <= SEARCH_DEPTH; depth++)
        {
            if (isTimeout) break;
            
            List<ScoredMove> scoredMoves = new List<ScoredMove>();
            
            foreach (AIMove move in legalMoves)
            {
                if (isTimeout) break;
                
                SimulateMove(move, out float oldVecX, out float oldVecY, out bool wasDead);
                float score = Minimax(depth - 1, -INFINITY, INFINITY, false);
                UndoMove(move, oldVecX, oldVecY, wasDead);
                
                scoredMoves.Add(new ScoredMove { Move = move, Score = score });
            }
            
            if (!isTimeout && scoredMoves.Count > 0)
            {
                scoredMoves.Sort((a, b) => b.Score.CompareTo(a.Score));
                bestMove = scoredMoves[0].Move;
                bestScore = scoredMoves[0].Score;

                // 将最佳走法移到列表首位，提高下一轮迭代剪枝效率
                legalMoves.Insert(0, bestMove);
                legalMoves.Remove(bestMove);
            }
        }
        
        if (!bestMove.IsValid && legalMoves.Count > 0)
        {
            bestMove = legalMoves[0];
        }

        moveCount++;
        Debug.Log($"[LunaticAI] 选择走法：棋子{bestMove.FromChessId}，评分{bestScore:F1}");
        return bestMove;
    }
    
    // ════════════════════════════════════════════════════════════════
    //  ★新增：开局库
    // ════════════════════════════════════════════════════════════════
    
    /// <summary>
    /// 从开局库中获取走法
    /// 如果当前局面匹配开局库，返回对应的走法；否则返回AIMove.Empty
    /// </summary>
    private AIMove GetOpeningMove(List<AIMove> legalMoves)
    {
        if (moveCount >= OpeningBook.Length) return AIMove.Empty;
        
        var entry = OpeningBook[moveCount];
        
        // 在合法走法中查找匹配的走法
        foreach (AIMove move in legalMoves)
        {
            if (move.FromChessId == entry.pieceId &&
                move.ToLogX == entry.toX &&
                move.ToLogY == entry.toY)
            {
                return move;
            }
        }
        
        // 开局库走法不合法（可能棋盘状态已偏离开局），回退到搜索
        return AIMove.Empty;
    }
    
    // ==================== Minimax算法 ====================
    
    private float Minimax(int depth, float alpha, float beta, bool isMaximizing, bool allowNull = true)
    {
        if ((System.DateTime.Now - searchStartTime).TotalMilliseconds > MAX_THINK_TIME)
        {
            isTimeout = true;
            // ★2026-11-21 修复：整棵树的分数固定为黑方视角（根是黑方），
            //   叶子不能再按"当前走子方"取视角——那会让奇数深度叶子符号翻转，
            //   "我丢大子"被算成占优（送子主根因）。
            return EvaluateBoard(true);
        }

        if (depth == 0)
        {
            return QuiescenceSearch(alpha, beta, isMaximizing, 6);
        }

        // ★方案一：Zobrist 哈希置换表查询（key 含走子方；深度/bound 决定是否可用）
        ulong hash = Zobrist.ComputeHash(isMaximizing);
        if (transpositionTable.TryProbe(hash, depth, alpha, beta, out float cachedScore))
        {
            return cachedScore;
        }

        List<AIMove> moves = evaluator.GenerateAllLegalMoves(forBlack: isMaximizing);

        if (moves.Count == 0)
        {
            // ★2026-11-21 修复：中国象棋里被将死"和"困毙（无合法走法）都判负，
            //   走子方输。旧代码把困毙返回 0（和棋）会低估危险。
            //   分数固定为黑方视角：黑方无路可走 → 极差；红方无路可走 → 极好。
            return isMaximizing ? -(INFINITY - (SEARCH_DEPTH - depth)) : (INFINITY - (SEARCH_DEPTH - depth));
        }

        // ★2026-11-21 修复 Null-Move 剪枝：旧写法照抄 negamax 的条件，但本搜索的
        //   分数轴固定为"黑方视角"，条件恰好写反——会把"我方即将被白吃"的分支
        //   剪成好棋（送子来源之一）。现在按固定视角正确改写：
        //   弃一手后对手仍然追不回阈值 → 直接截断。
        if (allowNull && depth >= 3 && !evaluator.IsInCheck(isMaximizing) && HasMajorPieces(isMaximizing))
        {
            if (isMaximizing)
            {
                // 黑方弃一手 → 红方节点（同一黑方视角窗口）：
                // 红方免费多走一手后黑方分仍 >= beta → 截断。
                float s = Minimax(depth - 1 - NULL_MOVE_R, beta - 1, beta, false, false);
                if (s >= beta) return beta;
            }
            else
            {
                // 红方弃一手 → 黑方节点：
                // 黑方免费多走一手后黑方分仍 <= alpha → 截断。
                float s = Minimax(depth - 1 - NULL_MOVE_R, alpha, alpha + 1, true, false);
                if (s <= alpha) return alpha;
            }
        }

        moves = OrderMoves(moves, depth);

        float alphaOrig = alpha;
        float betaOrig = beta;
        float bestScore = isMaximizing ? -INFINITY : INFINITY;
        int moveIndex = 0;
        bool firstMove = true;

        foreach (AIMove move in moves)
        {
            SimulateMove(move, out float oldVecX, out float oldVecY, out bool wasDead);

            float score;
            if (firstMove)
            {
                // ★方案一：PVS——第一个走法全窗口
                score = Minimax(depth - 1, alpha, beta, !isMaximizing);
            }
            else
            {
                // LMR：排序靠后的非吃子走法先减一层
                bool lmr = moveIndex >= LMR_THRESHOLD && move.CaptureId < 0 && depth > 2;
                int searchDepth = lmr ? depth - 1 - LMR_REDUCTION : depth - 1;

                if (isMaximizing)
                {
                    // 零窗口试探
                    score = Minimax(searchDepth, alpha, alpha + 1, false);
                    if (score > alpha && score < beta)
                    {
                        if (searchDepth < depth - 1)
                            score = Minimax(depth - 1, alpha, alpha + 1, false);
                        if (score > alpha && score < beta)
                            score = Minimax(depth - 1, alpha, beta, false);
                    }
                }
                else
                {
                    score = Minimax(searchDepth, beta - 1, beta, true);
                    if (score < beta && score > alpha)
                    {
                        if (searchDepth < depth - 1)
                            score = Minimax(depth - 1, beta - 1, beta, true);
                        if (score < beta && score > alpha)
                            score = Minimax(depth - 1, alpha, beta, true);
                    }
                }
            }

            UndoMove(move, oldVecX, oldVecY, wasDead);
            firstMove = false;

            if (isMaximizing)
            {
                if (score > bestScore) bestScore = score;
                if (score > alpha) alpha = score;

                if (alpha >= beta)
                {
                    // ★新增：记录Killer Move
                    if (move.CaptureId < 0)
                        killerMoves[depth] = move;
                    break;
                }
            }
            else
            {
                if (score < bestScore) bestScore = score;
                if (score < beta) beta = score;

                if (beta <= alpha)
                {
                    if (move.CaptureId < 0)
                        killerMoves[depth] = move;
                    break;
                }
            }
            moveIndex++;
        }

        // ★方案一：按截断情况写置换表（fail-soft bestScore + bound 标志）
        TTFlag flag;
        if (isMaximizing)
            flag = bestScore >= betaOrig ? TTFlag.LowerBound
                 : bestScore <= alphaOrig ? TTFlag.UpperBound
                 : TTFlag.Exact;
        else
            flag = bestScore <= alphaOrig ? TTFlag.UpperBound
                 : bestScore >= betaOrig ? TTFlag.LowerBound
                 : TTFlag.Exact;
        transpositionTable.Store(hash, depth, bestScore, flag);

        return bestScore;
    }

    /// <summary>★方案一：Null-Move 前提检查——走子方（forBlack 指定的一方）是否还有车/马/炮。</summary>
    private bool HasMajorPieces(bool forBlack)
    {
        for (int i = 0; i < 32; i++)
        {
            ChessManager.Chess c = ChessManager.ChessArray[i];
            if (c == null || c.Is_Dead) continue;
            if (c.Is_Red == forBlack) continue;   // 不是走子方的棋子
            if (c.Type == ChessManager.Chess.ChessType.车 ||
                c.Type == ChessManager.Chess.ChessType.马 ||
                c.Type == ChessManager.Chess.ChessType.炮)
                return true;
        }
        return false;
    }

    
    private float QuiescenceSearch(float alpha, float beta, bool isMaximizing, int depth)
    {
        // ★2026-11-21 修复：standPat 必须与整棵树同轴（黑方视角），
        //   旧代码按走子方取视角，红方节点的叶子符号是反的。
        float standPat = EvaluateBoard(true);
        
        if (depth == 0) return standPat;
        
        if (isMaximizing)
        {
            if (standPat >= beta) return beta;
            if (standPat > alpha) alpha = standPat;
        }
        else
        {
            if (standPat <= alpha) return alpha;
            if (standPat < beta) beta = standPat;
        }
        
        List<AIMove> moves = evaluator.GenerateAllLegalMoves(forBlack: isMaximizing);
        List<AIMove> tacticalMoves = new List<AIMove>();
        
        foreach (AIMove move in moves)
        {
            if (move.CaptureId >= 0 || IsCheckMove(move, isMaximizing))
            {
                tacticalMoves.Add(move);
            }
        }
        
        if (tacticalMoves.Count == 0) return standPat;
        
        tacticalMoves = OrderMoves(tacticalMoves, depth);
        
        foreach (AIMove move in tacticalMoves)
        {
            SimulateMove(move, out float oldVecX, out float oldVecY, out bool wasDead);
            float score = QuiescenceSearch(alpha, beta, !isMaximizing, depth - 1);
            UndoMove(move, oldVecX, oldVecY, wasDead);
            
            if (isMaximizing)
            {
                if (score >= beta) return beta;
                if (score > alpha) alpha = score;
            }
            else
            {
                if (score <= alpha) return alpha;
                if (score < beta) beta = score;
            }
        }
        
        return isMaximizing ? alpha : beta;
    }
    
    // ==================== 评估函数 ====================
    
    private float EvaluateBoard(bool forBlack)
    {
        float score = 0f;
        
        for (int i = 0; i < 32; i++)
        {
            ChessManager.Chess chess = ChessManager.ChessArray[i];
            if (chess == null || chess.Is_Dead) continue;
            
            float value = GetPieceValue(chess.Type);
            value += GetPositionBonus(chess);
            value += GetMobilityBonus(chess);
            value += GetKingSafetyBonus(chess);
            value += GetConnectivityBonus(chess);
            
            if (chess.Is_Red)
                score += value;
            else
                score -= value;
        }
        
        // ★新增：战术模式检测（替代LLM的局势理解）
        score += EvaluateTacticalPatterns();

        // ★方案二B：若 StreamingAssets/nn_weights.json 存在（Pikafish 蒸馏网络），
        //   网络分与规则分按权重混合；文件缺失时自动回退纯规则评估。
        if (NNEvaluator.IsAvailable)
        {
            float nnCp = NNEvaluator.EvaluatePositionRedCp();
            float mixed = score * (1f - NN_EVAL_WEIGHT) + nnCp * NN_EVAL_WEIGHT;
            return forBlack ? -mixed : mixed;
        }

        return forBlack ? -score : score;
    }
    
    // ════════════════════════════════════════════════════════════════
    //  ★新增：战术模式检测（替代LLM的战略理解）
    //  检测：捉双、钉子、闪击、牵制
    // ════════════════════════════════════════════════════════════════
    
    /// <summary>
    /// 评估战术模式
    /// 返回正数=红方有战术优势，负数=黑方有战术优势
    /// </summary>
    private float EvaluateTacticalPatterns()
    {
        float redTactics = 0f;
        float blackTactics = 0f;
        
        for (int i = 0; i < 32; i++)
        {
            ChessManager.Chess attacker = ChessManager.ChessArray[i];
            if (attacker == null || attacker.Is_Dead) continue;
            // 只检测车马炮的战术价值（兵卒士象相战术价值低）
            if (attacker.Type != ChessManager.Chess.ChessType.车 &&
                attacker.Type != ChessManager.Chess.ChessType.马 &&
                attacker.Type != ChessManager.Chess.ChessType.炮)
                continue;
            
            float tactics = CountTacticalValue(attacker);
            if (attacker.Is_Red)
                redTactics += tactics;
            else
                blackTactics += tactics;
        }
        
        return redTactics - blackTactics;
    }
    
    /// <summary>
    /// 统计单个棋子的战术价值
    /// 检测：能同时攻击多个高价值目标 = 捉双
    /// </summary>
    private float CountTacticalValue(ChessManager.Chess attacker)
    {
        float value = 0f;
        int attackerLogX = ToolManager.ChangeToLineX(attacker.Vec_X);
        int attackerLogY = ToolManager.ChangeToLineY(attacker.Vec_Y);
        
        // 统计该棋子能攻击多少个对方高价值棋子
        int valuableTargets = 0;
        float totalTargetValue = 0f;
        
        for (int i = 0; i < 32; i++)
        {
            ChessManager.Chess target = ChessManager.ChessArray[i];
            if (target == null || target.Is_Dead) continue;
            if (target.Is_Red == attacker.Is_Red) continue;
            
            int targetLogX = ToolManager.ChangeToLineX(target.Vec_X);
            int targetLogY = ToolManager.ChangeToLineY(target.Vec_Y);
            
            if (CanAttack(attacker.Type, attackerLogX, attackerLogY, targetLogX, targetLogY))
            {
                float targetValue = GetPieceValue(target.Type);
                // 只统计高价值目标（车马炮帅）
                if (targetValue >= 450)
                {
                    valuableTargets++;
                    totalTargetValue += targetValue;
                }
            }
        }
        
        // 捉双：同时攻击2个高价值目标 → 大加成
        if (valuableTargets >= 2)
        {
            value += 30 + valuableTargets * 15; // 捉双+30，捉三+45...
        }
        
        return value;
    }
    
    // ==================== 评估辅助方法 ====================
    
    private float GetPieceValue(ChessManager.Chess.ChessType type)
    {
        if (PieceValues.TryGetValue(type, out int value))
            return value;
        return 0f;
    }
    
    private float GetPositionBonus(ChessManager.Chess chess)
    {
        int logX = ToolManager.ChangeToLineX(chess.Vec_X);
        int logY = ToolManager.ChangeToLineY(chess.Vec_Y);
        
        if (logX < 0 || logX > 8 || logY < 0 || logY > 9) return 0;
        
        if (!chess.Is_Red) logY = 9 - logY;
        
        switch (chess.Type)
        {
            case ChessManager.Chess.ChessType.车:
                return RookPositionTable[logY, logX];
            case ChessManager.Chess.ChessType.马:
                return KnightPositionTable[logY, logX];
            case ChessManager.Chess.ChessType.炮:
                return CannonPositionTable[logY, logX];
            case ChessManager.Chess.ChessType.卒:
                return PawnPositionTable[logY, logX];
            default:
                return 0;
        }
    }
    
    private float GetMobilityBonus(ChessManager.Chess chess)
    {
        switch (chess.Type)
        {
            case ChessManager.Chess.ChessType.车: return 20;
            case ChessManager.Chess.ChessType.马: return 15;
            case ChessManager.Chess.ChessType.炮: return 18;
            default: return 0;
        }
    }
    
    private float GetKingSafetyBonus(ChessManager.Chess chess)
    {
        if (chess.Type != ChessManager.Chess.ChessType.帅) return 0;
        
        int logX = ToolManager.ChangeToLineX(chess.Vec_X);
        int logY = ToolManager.ChangeToLineY(chess.Vec_Y);
        
        float safety = 0f;
        
        for (int i = 0; i < 32; i++)
        {
            ChessManager.Chess protector = ChessManager.ChessArray[i];
            if (protector == null || protector.Is_Dead) continue;
            if (protector.Is_Red != chess.Is_Red) continue;
            
            if (protector.Type == ChessManager.Chess.ChessType.士 ||
                protector.Type == ChessManager.Chess.ChessType.象)
            {
                int px = ToolManager.ChangeToLineX(protector.Vec_X);
                int py = ToolManager.ChangeToLineY(protector.Vec_Y);
                
                if (Math.Abs(px - logX) <= 2 && Math.Abs(py - logY) <= 2)
                    safety += 15;
            }
        }
        
        return safety;
    }
    
    private float GetConnectivityBonus(ChessManager.Chess chess)
    {
        float bonus = 0f;
        
        if (chess.Type == ChessManager.Chess.ChessType.车)
        {
            for (int i = 0; i < 32; i++)
            {
                ChessManager.Chess other = ChessManager.ChessArray[i];
                if (other == null || other.Is_Dead || other.Id == chess.Id) continue;
                if (other.Is_Red != chess.Is_Red) continue;
                if (other.Type == ChessManager.Chess.ChessType.车)
                {
                    bonus += 25;
                    break;
                }
            }
        }
        
        return bonus;
    }
    
    // ==================== 辅助方法 ====================
    
    private bool IsCheckMove(AIMove move, bool isBlack)
    {
        ChessManager.Chess movingPiece = ChessManager.ChessArray[move.FromChessId];
        if (movingPiece == null) return false;
        
        for (int i = 0; i < 32; i++)
        {
            ChessManager.Chess king = ChessManager.ChessArray[i];
            if (king == null || king.Is_Dead) continue;
            if (king.Type != ChessManager.Chess.ChessType.帅) continue;
            // ★2026-11-21 修复：原来写反（== 跳过的是对方王），变成"检测攻击己方王"，
            //   将军走法排序/静态搜索的将军扩展全部失效。
            if (king.Is_Red != isBlack) continue;
            
            int kingLogX = ToolManager.ChangeToLineX(king.Vec_X);
            int kingLogY = ToolManager.ChangeToLineY(king.Vec_Y);
            
            if (CanAttack(movingPiece.Type, move.ToLogX, move.ToLogY, kingLogX, kingLogY))
                return true;
        }
        
        return false;
    }
    
    private bool CanAttack(ChessManager.Chess.ChessType type, int fromX, int fromY, int toX, int toY)
    {
        int dx = Math.Abs(fromX - toX);
        int dy = Math.Abs(fromY - toY);
        
        switch (type)
        {
            case ChessManager.Chess.ChessType.车:
                return dx == 0 || dy == 0;
            case ChessManager.Chess.ChessType.马:
                return (dx == 1 && dy == 2) || (dx == 2 && dy == 1);
            case ChessManager.Chess.ChessType.炮:
                return dx == 0 || dy == 0;
            default:
                return false;
        }
    }
    
    /// <summary>
    /// 走法排序（含Killer Move）
    /// 优先级：吃子(MVV-LVA) > Killer Move > 将军走法 > 普通走法
    /// </summary>
    private List<AIMove> OrderMoves(List<AIMove> moves, int depth = -1)
    {
        List<AIMove> captureMoves = new List<AIMove>();
        List<AIMove> killerMoveList = new List<AIMove>();
        List<AIMove> checkMoves = new List<AIMove>();
        List<AIMove> normalMoves = new List<AIMove>();
        
        AIMove killer = (depth >= 0 && depth < killerMoves.Length) ? killerMoves[depth] : AIMove.Empty;
        
        foreach (AIMove move in moves)
        {
            if (move.CaptureId >= 0)
            {
                captureMoves.Add(move);
            }
            else if (killer.IsValid && move.FromChessId == killer.FromChessId && 
                     move.ToLogX == killer.ToLogX && move.ToLogY == killer.ToLogY)
            {
                killerMoveList.Add(move);
            }
            else if (IsCheckMove(move, true))
            {
                checkMoves.Add(move);
            }
            else
            {
                normalMoves.Add(move);
            }
        }
        
        // MVV-LVA排序
        captureMoves.Sort((a, b) =>
        {
            ChessManager.Chess ca = a.CaptureId >= 0 ? ChessManager.ChessArray[a.CaptureId] : null;
            ChessManager.Chess cb = b.CaptureId >= 0 ? ChessManager.ChessArray[b.CaptureId] : null;
            ChessManager.Chess aa = ChessManager.ChessArray[a.FromChessId];
            ChessManager.Chess ab = ChessManager.ChessArray[b.FromChessId];
            
            float va = ca != null ? GetPieceValue(ca.Type) : 0;
            float vb = cb != null ? GetPieceValue(cb.Type) : 0;
            float aaVal = aa != null ? GetPieceValue(aa.Type) : 0;
            float abVal = ab != null ? GetPieceValue(ab.Type) : 0;
            
            return (vb - abVal).CompareTo(va - aaVal);
        });
        
        List<AIMove> result = new List<AIMove>();
        result.AddRange(captureMoves);
        result.AddRange(killerMoveList);
        result.AddRange(checkMoves);
        result.AddRange(normalMoves);
        
        return result;
    }
    
    /// <summary>
    /// 获取棋盘状态键（用于置换表）
    /// ★方案一：已废弃——改用 Zobrist.ComputeHash（见 TranspositionTable.cs）。
    /// </summary>

    private void SimulateMove(AIMove move, out float oldVecX, out float oldVecY, out bool wasDead)
    {
        ChessManager.Chess movingPiece = ChessManager.ChessArray[move.FromChessId];
        
        oldVecX = movingPiece.Vec_X;
        oldVecY = movingPiece.Vec_Y;
        wasDead = false;
        
        movingPiece.Vec_X = ToolManager.ChangeBackX(move.ToLogX);
        movingPiece.Vec_Y = ToolManager.ChangeBackY(move.ToLogY);
        
        if (move.CaptureId >= 0 && move.CaptureId < 32)
        {
            ChessManager.Chess captured = ChessManager.ChessArray[move.CaptureId];
            if (captured != null)
            {
                wasDead = captured.Is_Dead;
                captured.Is_Dead = true;
            }
        }
    }
    
    private void UndoMove(AIMove move, float oldVecX, float oldVecY, bool wasDead)
    {
        ChessManager.Chess movingPiece = ChessManager.ChessArray[move.FromChessId];
        
        movingPiece.Vec_X = oldVecX;
        movingPiece.Vec_Y = oldVecY;
        
        if (move.CaptureId >= 0 && move.CaptureId < 32)
        {
            ChessManager.Chess captured = ChessManager.ChessArray[move.CaptureId];
            if (captured != null)
            {
                captured.Is_Dead = wasDead;
            }
        }
    }
    
    // ==================== 数据结构 ====================
    
    private struct ScoredMove
    {
        public AIMove Move;
        public float Score;
    }
}

// ════════════════════════════════════════════════════════════════════
//  LLM 配置与请求/响应数据（JsonUtility 要求 [Serializable] + public 字段）
// ════════════════════════════════════════════════════════════════════

[Serializable]
public class LLMConfigData
{
    public bool enabled = true;
    public string apiUrl = "https://api.deepseek.com/chat/completions";
    public string model = "deepseek-chat";
    public string apiKey = "";
    public int timeoutSeconds = 60;   // 思考模式耗时更长，默认从 20 提到 60
    public float temperature = 0.3f;
    /// <summary>★2026-11-28：true = 请求带 thinking 参数开启思考模式（DeepSeek Chat Completions API 的官方开关）。</summary>
    public bool thinkingEnabled = true;
}

public static class LLMConfig
{
    /// <summary>
    /// 读取 StreamingAssets/llm_config.json；环境变量 DEEPSEEK_API_KEY 优先。
    /// 文件不存在/解析失败返回 null，Lunatic 自动使用本地搜索。
    /// </summary>
    public static LLMConfigData Load()
    {
        try
        {
            string path = Path.Combine(Application.streamingAssetsPath, "llm_config.json");
            if (!File.Exists(path))
            {
                Debug.LogWarning("[LLMConfig] 未找到 " + path + "，Lunatic 将使用本地搜索。");
                return null;
            }

            string json = File.ReadAllText(path);
            LLMConfigData cfg = JsonUtility.FromJson<LLMConfigData>(json);
            if (cfg == null)
            {
                Debug.LogWarning("[LLMConfig] llm_config.json 解析失败，Lunatic 将使用本地搜索。");
                return null;
            }

            // 环境变量优先，便于不把 Key 写进文件
            string envKey = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
            if (!string.IsNullOrEmpty(envKey)) cfg.apiKey = envKey;

            if (string.IsNullOrEmpty(cfg.apiUrl)) cfg.apiUrl = "https://api.deepseek.com/chat/completions";
            if (string.IsNullOrEmpty(cfg.model)) cfg.model = "deepseek-chat";
            if (cfg.timeoutSeconds <= 0) cfg.timeoutSeconds = 60;   // 思考模式耗时更长

            return cfg;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[LLMConfig] 读取配置失败: " + e.Message);
            return null;
        }
    }
}

[Serializable]
public class ChatMessage
{
    public string role;
    public string content;
}

[Serializable]
public class ChatRequest
{
    public string model;
    public ChatMessage[] messages;
    public float temperature;
    public int max_tokens;
    public bool stream;
}

/// <summary>★2026-11-28：思考模式请求体——不传 temperature（思考模式不支持），
/// 不传 max_tokens（避免推理 token 被小额度截断，用 API 思考模式默认 64K 预算）。</summary>
[Serializable]
public class ChatRequestThinking
{
    public string model;
    public ChatMessage[] messages;
    public bool stream;
    public ThinkingConfig thinking;
}

/// <summary>★2026-11-28：DeepSeek Chat Completions 的 thinking 开关：{"type":"enabled"/"disabled"}。</summary>
[Serializable]
public class ThinkingConfig
{
    public string type;
}

/// <summary>响应侧消息：思考模式会额外返回 reasoning_content（思维链），与 content 平级。
/// ★与请求侧 ChatMessage 分开定义，避免把 reasoning_content:null 序列化进请求体。</summary>
[Serializable]
public class ChatRespMessage
{
    public string role;
    public string content;
    public string reasoning_content;
}

[Serializable]
public class ChatChoice
{
    public ChatRespMessage message;
}

[Serializable]
public class ChatError
{
    public string message;
}

[Serializable]
public class ChatResponse
{
    public ChatChoice[] choices;
    public ChatError error;
}
