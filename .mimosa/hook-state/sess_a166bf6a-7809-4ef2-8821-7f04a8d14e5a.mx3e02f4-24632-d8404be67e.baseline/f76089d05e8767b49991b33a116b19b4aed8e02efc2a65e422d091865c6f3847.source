/* ════════════════════════════════════════════════════════════════════
 *  RTUI.cs — EX 模式 UI 管理器（替换经典 游戏界面UI）
 *
 *  ★2026-11-21 重写：不再用代码生成任何 UI（旧版运行时建 Canvas/侧栏/卡槽
 *  的实现已废弃，备份在 _backup_20261121/）。全部 UI 都是 EX 场景里的对象，
 *  由 Inspector 接线到本组件，运行时只做"更新内容/切换激活"。
 *
 *  收编原先零散的 UI 逻辑：
 *   1. 难度显示 —— 原 游戏界面UI.Start() 按 PlayerPrefs 的 Difficulty
 *      激活四个难度标签之一（Easy/Normal/Hard/Lunatic）；
 *   2. 正计时 + 阶段提示文本 —— 原 RTGameController.UpdatePhaseUI 的文本部分；
 *   3. 卡槽 —— 旧版用运行时文字卡片，现为场景对象，直接用棋子精灵图片
 *      （顺序：车 马 炮 象 士 卒；部署/资源机制回来后在此挂接逻辑）。
 *
 *  场景接线（EX模式游戏界面.unity）：
 *    本组件挂在 游戏界面UI 同一个物体上（代替被禁用的 游戏界面UI）；
 *    计时文本/阶段文本 —— 顶部居中的两个 TMP 文本；
 *    Easy/Normal/Hard/Lunatic —— 左侧大图上的四个难度小图；
 *    卡槽图片 —— 六个棋子图片卡槽（车马炮象士卒）。
 * ════════════════════════════════════════════════════════════════════ */
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public class RTUI : MonoBehaviour
{
    [Header("计时与阶段（场景 TMP 文本）")]
    public TMP_Text 计时文本;                // 正计时 mm:ss
    public TMP_Text 阶段文本;                // 当前阶段提示

    [Header("难度显示（左侧四个难度小图，开始界面写入 Difficulty 后在这里点亮）")]
    public GameObject Easy;
    public GameObject Normal;
    public GameObject Hard;
    public GameObject Lunatic;

    [Header("军饷与提示（场景 TMP 文本）")]
    public TMP_Text 军饷文本;                // 军饷数额（部署扣费显示）
    public TMP_Text 提示文本;                // 护驾/部署引导/军饷不足等临时提示

    private float msgUntil;                  // 提示自动隐藏时间（unscaled）

    // ── 卡槽拖动状态 ──
    private int dragCard = -1;               // 正在拖动的卡槽序号，-1=无
    private bool dragMoved;                  // 是否已超过拖动阈值（区分"点击"与"拖动"）
    private Vector2 dragStartMouse;          // 按下时的鼠标位置
    private GameObject dragGhost;            // 拖动时生成的跟随幻影（松手销毁）
    private const float DRAG_THRESHOLD = 15f; // 拖动判定阈值（像素）

    [Header("卡槽（棋盒样式，顺序：车 马 炮 象 士 卒）")]
    public List<Image> 卡槽底板;             // 卡槽本体 = 深色底板（点击命中用）
    public List<Image> 卡槽暗图;             // 子物体：棋子暗色剪影（CD 中的"全暗"状态）
    public List<Image> 卡槽亮图;             // 子物体：棋子正常图（Filled 垂直自下而上，随 CD 恢复升起）

    // ── 与 RTGameController / RTConfig 的接线 ──
    private RTGameController g;   // 主控制器（Awake 时 Bind 进来）

    /// <summary>卡槽对应的棋子类型（顺序与 卡槽图片 一致：车 马 炮 象 士 卒）。</summary>
    public static readonly ChessManager.Chess.ChessType[] CardTypes =
    {
        ChessManager.Chess.ChessType.车,
        ChessManager.Chess.ChessType.马,
        ChessManager.Chess.ChessType.炮,
        ChessManager.Chess.ChessType.象,
        ChessManager.Chess.ChessType.士,
        ChessManager.Chess.ChessType.卒,
    };

    /// <summary>第 i 张卡槽对应棋子的行动费用（数值取自 RTConfig，部署机制接入后使用）。</summary>
    public float GetCardCost(int index)
    {
        if (index < 0 || index >= CardTypes.Length) return 0f;
        return RTConfig.CostOf(CardTypes[index]);
    }

    /// <summary>RTGameController.Awake 时反向绑定，供卡槽状态读取对局数据。</summary>
    public void Bind(RTGameController controller)
    {
        g = controller;
    }

    // 阶段名与 RTGameController 的阶段判定一致（时间点在 RTConfig）
    private static readonly string[] PhaseNames =
        { "开局", "部署解锁", "加速资源", "部署CD减缓", "禁止部署", "材料结算" };

    private void Start()
    {
        // ★原 游戏界面UI 的零散逻辑：按难度点亮对应标签
        ShowDifficulty(PlayerPrefs.GetString("Difficulty", "Normal"));

        // 计时文本初始值（避免进场显示 00:00 以外的残留）
        UpdateTimer(0);
    }

    /// <summary>
    /// 难度显示：激活对应标签，其余隐藏（复刻 游戏界面UI.Start 的分支逻辑）。
    /// </summary>
    public void ShowDifficulty(string difficulty)
    {
        if (Easy != null) Easy.SetActive(difficulty == "Easy");
        if (Normal != null) Normal.SetActive(difficulty == "Normal");
        if (Hard != null) Hard.SetActive(difficulty == "Hard");
        if (Lunatic != null) Lunatic.SetActive(difficulty == "Lunatic");
        Debug.Log($"[RTUI] 难度显示: {difficulty}");
    }

    /// <summary>正计时 mm:ss（由 RTGameController 每秒调用一次）。</summary>
    public void UpdateTimer(int totalSeconds)
    {
        if (计时文本 != null)
            计时文本.text = string.Format("{0:00}:{1:00}", totalSeconds / 60, totalSeconds % 60);
    }

    /// <summary>阶段提示（由 RTGameController 在阶段变化时调用，phase 0~5）。</summary>
    public void UpdatePhase(int phase)
    {
        if (phase < 0 || phase >= PhaseNames.Length) return;
        if (阶段文本 != null) 阶段文本.text = "阶段：" + PhaseNames[phase];
    }

    /// <summary>军饷显示（红黑双资源，由 RTGameController 推送，扣费后立即刷新）。</summary>
    public void UpdateRes(float redRes, float blackRes)
    {
        if (军饷文本 != null)
            军饷文本.text = "红饷 " + Mathf.FloorToInt(redRes) + "   黑饷 " + Mathf.FloorToInt(blackRes);
    }

    /// <summary>
    /// 临时提示（护驾/部署引导/军饷不足等），duration 秒后自动隐藏。
    /// </summary>
    public void ShowMessage(string msg, float duration = 2.5f)
    {
        if (提示文本 == null) return;
        提示文本.text = msg;
        提示文本.gameObject.SetActive(true);
        msgUntil = Time.unscaledTime + duration;
    }

    /// <summary>
    /// 卡槽 CD 视觉：progress 0=刚进入 CD（亮层收起，只剩暗色剪影）→
    /// 1=恢复完成（亮层自下而上铺满，显示正常棋子）。
    /// </summary>
    public void SetCardCd(int index, float progress01)
    {
        if (index < 0 || index >= 卡槽亮图.Count || 卡槽亮图[index] == null) return;
        卡槽亮图[index].fillAmount = Mathf.Clamp01(progress01);
    }

    private void Update()
    {
        // 提示文本自动隐藏
        if (提示文本 != null && 提示文本.gameObject.activeSelf && Time.unscaledTime >= msgUntil)
            提示文本.gameObject.SetActive(false);

        if (g == null) return;

        // ══ 卡槽交互：点击（进入选点部署）与拖动（生成跟随幻影，松手即部署）并行 ══
        if (Input.GetMouseButtonDown(0) && EventSystem.current != null && !g.IsPlacingDeploy)
        {
            int idx = CardUnderMouse();
            if (idx >= 0)
            {
                if (g.CardCdRemaining(idx) > 0f)
                {
                    g.OnCardClicked(idx);   // CD 中：由控制器弹"冷却中"提示
                }
                else
                {
                    dragCard = idx;
                    dragStartMouse = Input.mousePosition;
                    dragMoved = false;
                    SpawnDragGhost(idx);    // ★生成跟随鼠标的棋子幻影（卡槽本体不动）
                }
            }
        }
        else if (dragCard >= 0 && Input.GetMouseButton(0))
        {
            if (Vector2.Distance((Vector2)Input.mousePosition, dragStartMouse) > DRAG_THRESHOLD)
                dragMoved = true;
            if (dragMoved && dragGhost != null)
            {
                // 幻影跟随鼠标（ScreenSpaceOverlay：屏幕坐标即 UI 坐标）
                dragGhost.transform.position = Input.mousePosition;
            }
        }
        else if (dragCard >= 0 && Input.GetMouseButtonUp(0))
        {
            if (dragMoved)
                g.TryDeployAtScreen(Input.mousePosition, dragCard);   // 拖到棋盘松手 → 就地生成新棋子
            else
                g.OnCardClicked(dragCard);                            // 原地点击 → 进入选点部署
            if (dragGhost != null) Destroy(dragGhost);                // 幻影用完即删
            dragGhost = null;
            dragCard = -1;
            dragMoved = false;
        }

        // 卡槽视觉（每帧刷新）：不可用=全暗；可用=按 CD 进度底部变亮逐渐上升
        for (int i = 0; i < 卡槽亮图.Count && i < 6; i++)
            SetCardCd(i, g.CardAvailable(i) ? g.CardCdProgress(i) : 0f);
    }

    /// <summary>生成拖动幻影：一张跟随鼠标的棋子图（卡槽本体保持不动）。</summary>
    private void SpawnDragGhost(int index)
    {
        if (index < 0 || index >= 卡槽亮图.Count || 卡槽亮图[index] == null) return;

        dragGhost = new GameObject("拖动棋子幻影", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var canvasT = 卡槽亮图[index].canvas != null ? 卡槽亮图[index].canvas.transform : null;
        if (canvasT != null) dragGhost.transform.SetParent(canvasT, false);
        else dragGhost.transform.SetParent(卡槽亮图[index].transform.parent, false);

        var rt = dragGhost.GetComponent<RectTransform>();
        rt.sizeDelta = new Vector2(110f, 110f);
        rt.position = Input.mousePosition;

        var img = dragGhost.GetComponent<Image>();
        img.sprite = 卡槽亮图[index].sprite;
        img.color = new Color(1f, 1f, 1f, 0.9f);
        img.raycastTarget = false;              // 幻影不参与射线，不影响棋盘点击
        img.preserveAspect = true;
    }

    /// <summary>鼠标下命中的卡槽序号（无则 -1）。</summary>
    private int CardUnderMouse()
    {
        if (EventSystem.current == null) return -1;
        var ped = new PointerEventData(EventSystem.current) { position = Input.mousePosition };
        var results = new List<RaycastResult>();
        EventSystem.current.RaycastAll(ped, results);
        foreach (var r in results)
        {
            for (int i = 0; i < 卡槽底板.Count; i++)
            {
                if (卡槽底板[i] != null && r.gameObject == 卡槽底板[i].gameObject)
                    return i;
            }
        }
        return -1;
    }
}
