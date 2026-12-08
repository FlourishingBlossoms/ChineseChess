using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// AI管理器 - 负责根据难度选择不同的AI策略
/// 这是AI系统的入口点，所有AI决策都通过这个类来调度
/// </summary>
public class AIManager : MonoBehaviour
{
    public static AIManager Instance { get; private set; }
    
    // 当前难度设置
    private string currentDifficulty;
    
    // 四个不同难度的AI实例
    private EasyAI easyAI;
    private NormalAI normalAI;
    private HardAI hardAI;
    private LunaticAI lunaticAI;
    
    // AI思考状态
    public bool IsThinking { get; private set; }
    
    private void Awake()
    {
        // 单例模式：确保整个游戏只有一个AIManager实例
        if (Instance == null)
        {
            Instance = this;
            DontDestroyOnLoad(gameObject);
        }
        else
        {
            Destroy(gameObject);
        }
    }
    
    private void Start()
    {
        // 从PlayerPrefs获取当前难度设置（游戏界面UI 的 Start 顺序不确定，加 PlayerPrefs 兜底）
        currentDifficulty = 游戏界面UI.Difficulty;
        if (string.IsNullOrEmpty(currentDifficulty))
            currentDifficulty = PlayerPrefs.GetString("Difficulty", "Easy");

        Debug.Log($"[AIManager] 当前难度: {currentDifficulty}");

        // 初始化四个难度的AI
        InitializeAIs();
    }
    
    /// <summary>
    /// 初始化所有难度的AI实例
    /// 每个AI都有不同的决策算法和策略
    /// </summary>
    private void InitializeAIs()
    {
        // Easy: 简单AI - 随机选择合法走法
        easyAI = new EasyAI();
        
        // Normal: 普通AI - 使用评估函数进行浅层搜索
        normalAI = new NormalAI();
        
        // Hard: 困难AI - 使用神经网络 + Minimax算法
        hardAI = new HardAI();
        
        // Lunatic: 疯狂AI - 本地最强搜索；其 LLM 选步工具供 Easy/Normal 调用
        lunaticAI = new LunaticAI();
    }
    
    /// <summary>
    /// 同步获取最佳走法（非 Lunatic 或本地兜底用）。
    /// Lunatic 的 LLM 版本请用 GetBestMoveAsync，避免阻塞主线程。
    /// </summary>
    public AIMove GetBestMove()
    {
        IsThinking = true;
        AIMove bestMove = GetBestMoveLocal();
        IsThinking = false;
        return bestMove;
    }

    /// <summary>本地 AI 选择（Easy/Normal/Hard/Lunatic 本地搜索）。</summary>
    private AIMove GetBestMoveLocal()
    {
        AIMove bestMove = AIMove.Empty;

        try
        {
            switch (currentDifficulty)
            {
                case "Easy":
                    bestMove = easyAI.GetBestMove();
                    break;
                case "Normal":
                    bestMove = normalAI.GetBestMove();
                    break;
                case "Hard":
                    bestMove = hardAI.GetBestMove();
                    break;
                case "Lunatic":
                    bestMove = lunaticAI.GetBestMove();
                    break;
                default:
                    bestMove = easyAI.GetBestMove();
                    break;
            }
        }
        catch (Exception e)
        {
            Debug.LogError($"AI计算出错: {e.Message}");
            bestMove = easyAI.GetBestMove();
        }

        return bestMove;
    }

    /// <summary>
    /// 异步获取最佳走法。
    /// ★2026-11-28：四个难度（Easy/Normal/Hard/Lunatic）统一先走 LLM（思考模式，
    ///   llm_config.json 的 thinkingEnabled 开关）；LLM 失败/超时/非法时回退到
    ///   对应难度的本地 AI（Easy/Normal 浅层搜索，Hard/Lunatic 深度搜索）。
    /// 回调在主线程（协程恢复后）执行。
    /// </summary>
    public void GetBestMoveAsync(Action<AIMove> onDone)
    {
        StartCoroutine(GetBestMoveCoroutine(onDone));
    }

    private IEnumerator GetBestMoveCoroutine(Action<AIMove> onDone)
    {
        IsThinking = true;
        AIMove bestMove = AIMove.Empty;

        // ★2026-11-28：Hard / Lunatic 也接入 LLM（思考模式），四个难度统一
        //   LLM 优先 + 本地引擎兜底。LLM 挂了不影响可玩性（走本地搜索）。
        bool useLLM = lunaticAI != null && lunaticAI.UseLLM;

        if (useLLM)
        {
            bool llmDone = false;
            yield return lunaticAI.GetBestMoveLLMCoroutine(m =>
            {
                bestMove = m;
                llmDone = true;
            });

            if (llmDone && bestMove.IsValid)
            {
                IsThinking = false;
                onDone?.Invoke(bestMove);
                yield break;
            }

            Debug.LogWarning($"[AIManager] {currentDifficulty} 的 LLM 未返回有效走法，回退本地搜索");
        }

        // 本地搜索可能耗时 5~7 秒。放到线程池执行，避免阻塞 Unity 主线程，
        // 否则搜索期间动画、UI 全部冻结，看起来像“AI 思考卡死”。
        // 搜索只临时改写 ChessArray 的逻辑坐标，玩家输入由 选择象棋.isAIThinking 拦截。
        Task<AIMove> searchTask = Task.Run(() => GetBestMoveLocal());
        while (!searchTask.IsCompleted)
            yield return null;

        if (searchTask.IsFaulted)
        {
            Exception ex = searchTask.Exception != null
                ? searchTask.Exception.GetBaseException()
                : null;
            Debug.LogError($"[AIManager] 本地搜索线程异常: {ex?.Message}");
            bestMove = AIMove.Empty;
        }
        else
        {
            bestMove = searchTask.Result;
        }

        IsThinking = false;
        onDone?.Invoke(bestMove);
    }
    
    /// <summary>
    /// 更新难度设置
    /// </summary>
    public void SetDifficulty(string difficulty)
    {
        currentDifficulty = difficulty;
        PlayerPrefs.SetString("Difficulty", difficulty);
        PlayerPrefs.Save();
    }
}

/// <summary>
/// AI走法结构体
/// 用于存储一次完整的移动信息
/// </summary>
public struct AIMove
{
    public int FromChessId;      // 起始棋子ID
    public int FromLogX;         // 起始列坐标
    public int FromLogY;         // 起始行坐标
    public int ToLogX;           // 目标列坐标
    public int ToLogY;           // 目标行坐标
    public int CaptureId;        // 被吃棋子ID（-1表示没有吃子）
    public float Score;          // 这步棋的评分
    
    /// <summary>
    /// 创建一个空的走法
    /// </summary>
    public static AIMove Empty => new AIMove 
    { 
        FromChessId = -1, 
        FromLogX = -1, 
        FromLogY = -1, 
        ToLogX = -1, 
        ToLogY = -1, 
        CaptureId = -1, 
        Score = float.MinValue 
    };
    
    /// <summary>
    /// 判断是否是有效的走法
    /// </summary>
    public bool IsValid => FromChessId >= 0;
}
