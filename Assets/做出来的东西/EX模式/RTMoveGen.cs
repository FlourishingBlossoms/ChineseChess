/* ════════════════════════════════════════════════════════════════════
 *  RTMoveGen.cs — EX 模式的规则检查与走法生成（★2026-11-21 职责升级）
 *
 *  ★本文件现在是 EX 场景的规则检查，替换经典的 规则检测/CheckMoveRules：
 *    EX 自由模式（复制单人模式场景 + 选择象棋 Free 分支）的走法合法性
 *    全部由本文件的 CheckMoveRules 判定。
 *
 *  与经典 规则检测 的语义差异（EX 设计如此）：
 *  1. 不做"送将"预检：EX 取消将军判定（吃掉将帅直接获胜，允许弃将）；
 *  2. 不做"对将"限制；
 *  3. 支持生产出来的仕（id 32+，Type=士），经典 ChessArray 固定 32 子装不下。
 *
 *  ★卫已并入仕（2026-11-21）：不再有独立棋子类型——生产出来的棋子就是
 *    普通的仕（Type=士、普通外观、按士计价/计CD/参与护驾），
 *    走法即经典仕的九宫斜走，无任何特殊分支。
 *
 *  本文件同时保留自包含的整表走法生成（Targets），供 RT AI 使用；
 *  ChessArray 适配层（FromChessArray/CheckMoveRules）仅依赖 ToolManager 坐标换算。
 * ════════════════════════════════════════════════════════════════════ */
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// EX 模式棋子。标准 32 子 + 生产出来的仕（id 32+，Type=士，与普通仕无差别）。
///
/// 逻辑与表现分离：
/// - X/Y 是逻辑坐标，走子/吃子/AI 判定全部以它为准，走子时立即更新；
/// - Obj 是场景里的 GameObject，位置由 RTGameController 的动画逻辑平滑追上，
///   这样逻辑上已经落子，但玩家能看到 0.15 秒的移动过程。
/// </summary>
public class RTUnit
{
    public int Id;                                                  // 0-31 标准棋子；32+ 为生产出来的仕
    public bool IsRed;                                              // 红方/黑方
    public ChessManager.Chess.ChessType Type;                        // 棋子类型（生产的仕 = 士）
    public int X, Y;                                                // 逻辑坐标（列 0-8，行 0-9，行 0 红方底线）
    public bool Dead;                                               // 是否已阵亡（被吃/护驾牺牲）
    public GameObject Obj;                                          // 场景中的表现对象

    // ---------- 移动动画（仅表现层，不参与规则判定） ----------
    public Vector3 AnimStart;      // 本次动画起点（世界坐标）
    public Vector3 AnimTarget;     // 本次动画终点（世界坐标）
    public float AnimStartTime;    // 动画开始时间（Time.time）
    public bool Animating;         // 是否正在播放移动动画

    public string DisplayName
    {
        get
        {
            switch (Type)
            {
                case ChessManager.Chess.ChessType.车: return "车";
                case ChessManager.Chess.ChessType.马: return "马";
                case ChessManager.Chess.ChessType.炮: return "炮";
                case ChessManager.Chess.ChessType.象: return IsRed ? "相" : "象";
                case ChessManager.Chess.ChessType.士: return IsRed ? "仕" : "士";
                case ChessManager.Chess.ChessType.帅: return IsRed ? "帅" : "将";
                case ChessManager.Chess.ChessType.卒: return IsRed ? "兵" : "卒";
            }
            return "?";
        }
    }
}

public static class RTMoveGen
{
    private static readonly Vector2Int[] Dir4 =
        { new Vector2Int(1, 0), new Vector2Int(-1, 0), new Vector2Int(0, 1), new Vector2Int(0, -1) };
    private static readonly Vector2Int[] Diag =
        { new Vector2Int(1, 1), new Vector2Int(1, -1), new Vector2Int(-1, 1), new Vector2Int(-1, -1) };

    private static readonly Vector2Int[] HorseJumps =
    {
        new Vector2Int(1, 2), new Vector2Int(-1, 2), new Vector2Int(1, -2), new Vector2Int(-1, -2),
        new Vector2Int(2, 1), new Vector2Int(2, -1), new Vector2Int(-2, 1), new Vector2Int(-2, -1)
    };

    public static RTUnit At(List<RTUnit> units, int x, int y)
    {
        for (int i = 0; i < units.Count; i++)
        {
            RTUnit u = units[i];
            if (!u.Dead && u.X == x && u.Y == y) return u;
        }
        return null;
    }

    /// <summary>
    /// 生成该棋子的全部合法落点（目标为空格或敌方棋子，含吃将）。
    ///
    /// 与经典模式的差异：
    /// - 不做“送将”检查：EX 允许弃将，吃将即胜；
    /// - 不做“对将”检查：设计上取消将军判定；
    /// - 可以生成“吃掉对方将/帅”的落点，由 RTGameController 处理护驾/胜负。
    ///
    /// 走法规则与中国象棋一致：
    /// 车直线、炮隔一子吃、马蹩腿、象塞眼且不过河、士/卫九宫斜走、
    /// 帅九宫直走、卒过河后可横走。
    /// </summary>
    public static List<Vector2Int> Targets(List<RTUnit> units, RTUnit u)
    {
        List<Vector2Int> res = new List<Vector2Int>();
        bool red = u.IsRed;

        switch (u.Type)
        {
            case ChessManager.Chess.ChessType.车:
                foreach (Vector2Int d in Dir4) Slide(units, u, d.x, d.y, res);
                break;

            case ChessManager.Chess.ChessType.炮:
                foreach (Vector2Int d in Dir4) CannonLine(units, u, d.x, d.y, res);
                break;

            case ChessManager.Chess.ChessType.马:
                foreach (Vector2Int j in HorseJumps)
                {
                    int legX = u.X + (Mathf.Abs(j.x) == 2 ? j.x / 2 : 0);
                    int legY = u.Y + (Mathf.Abs(j.y) == 2 ? j.y / 2 : 0);
                    if (At(units, legX, legY) != null) continue;   // 马腿被蹩
                    AddTarget(units, u, u.X + j.x, u.Y + j.y, res);
                }
                break;

            case ChessManager.Chess.ChessType.象:
                foreach (Vector2Int d in Diag)
                {
                    int tx = u.X + 2 * d.x, ty = u.Y + 2 * d.y;
                    // 象眼 + 不能过河（红 0-4 行，黑 5-9 行）
                    if (!InBoard(tx, ty)) continue;
                    if (!((red && ty <= 4) || (!red && ty >= 5))) continue;
                    if (At(units, u.X + d.x, u.Y + d.y) != null) continue;   // 象眼被塞
                    AddTarget(units, u, tx, ty, res);
                }
                break;

            case ChessManager.Chess.ChessType.士:   // 仕/士（含生产出来的仕，规则相同）
                foreach (Vector2Int d in Diag)
                {
                    int tx = u.X + d.x, ty = u.Y + d.y;
                    if (!InPalace(tx, ty, red)) continue;
                    AddTarget(units, u, tx, ty, res);
                }
                break;

            case ChessManager.Chess.ChessType.帅:
                foreach (Vector2Int d in Dir4)
                {
                    int tx = u.X + d.x, ty = u.Y + d.y;
                    if (!InPalace(tx, ty, red)) continue;
                    AddTarget(units, u, tx, ty, res);
                }
                break;

            case ChessManager.Chess.ChessType.卒:
            {
                int fwd = red ? 1 : -1;
                AddTarget(units, u, u.X, u.Y + fwd, res);
                bool crossed = red ? u.Y >= 5 : u.Y <= 4;
                if (crossed)
                {
                    AddTarget(units, u, u.X - 1, u.Y, res);
                    AddTarget(units, u, u.X + 1, u.Y, res);
                }
                break;
            }
        }
        return res;
    }

    private static void Slide(List<RTUnit> units, RTUnit u, int dx, int dy, List<Vector2Int> res)
    {
        int x = u.X + dx, y = u.Y + dy;
        while (InBoard(x, y))
        {
            RTUnit q = At(units, x, y);
            if (q == null)
            {
                res.Add(new Vector2Int(x, y));
            }
            else
            {
                if (q.IsRed != u.IsRed) res.Add(new Vector2Int(x, y));   // 吃子后停
                return;
            }
            x += dx; y += dy;
        }
    }

    private static void CannonLine(List<RTUnit> units, RTUnit u, int dx, int dy, List<Vector2Int> res)
    {
        int x = u.X + dx, y = u.Y + dy;
        bool screen = false;
        while (InBoard(x, y))
        {
            RTUnit q = At(units, x, y);
            if (!screen)
            {
                if (q == null) res.Add(new Vector2Int(x, y));
                else screen = true;
            }
            else if (q != null)
            {
                if (q.IsRed != u.IsRed) res.Add(new Vector2Int(x, y));   // 隔一子吃
                return;
            }
            x += dx; y += dy;
        }
    }

    private static void AddTarget(List<RTUnit> units, RTUnit u, int x, int y, List<Vector2Int> res)
    {
        if (!InBoard(x, y)) return;
        RTUnit q = At(units, x, y);
        if (q == null || q.IsRed != u.IsRed) res.Add(new Vector2Int(x, y));
    }

    public static bool InBoard(int x, int y) => x >= 0 && x <= 8 && y >= 0 && y <= 9;

    public static bool InPalace(int x, int y, bool red)
    {
        if (x < 3 || x > 5) return false;
        return red ? (y >= 0 && y <= 2) : (y >= 7 && y <= 9);
    }

    // ════════════════════════════════════════════════════════════════
    //  ★2026-11-21 EX 场景的规则检查（替换经典 规则检测/CheckMoveRules）
    //
    //  选择象棋 在 EX 自由模式（GameMode.Free）下走法合法性改由这里判定。
    //  与经典实现的差异：不做送将预检（允许弃将，吃将即胜，由 CheckGameOver
    //  结算）、不做对将限制；走法模式本身（车马炮象士帅卒）与经典完全一致。
    // ════════════════════════════════════════════════════════════════

    /// <summary>把 ChessManager.ChessArray 的棋子转成 RTUnit 列表（坐标取逻辑坐标，死子标记 Dead）。</summary>
    public static List<RTUnit> FromChessArray()
    {
        List<RTUnit> units = new List<RTUnit>();
        ChessManager.Chess[] arr = ChessManager.ChessArray;
        for (int i = 0; i < arr.Length; i++)
        {
            ChessManager.Chess c = arr[i];
            if (c == null) continue;

            int x = ToolManager.ChangeToLineX(c.Vec_X);
            int y = ToolManager.ChangeToLineY(c.Vec_Y);

            units.Add(new RTUnit
            {
                Id = c.Id,
                IsRed = c.Is_Red,
                Type = c.Type,
                X = x,
                Y = y,
                Dead = c.Is_Dead || x < 0 || x > 8 || y < 0 || y > 9,   // 坐标异常的棋子视为不存在
                Obj = c.Obj
            });
        }
        return units;
    }

    /// <summary>
    /// EX 场景的走法合法性检查（签名与经典 CheckMoveRules 一致，便于直接替换）。
    /// 返回 true = (targetLogX, targetLogY) 在该棋子的合法落点表内（空格或敌方棋子）。
    /// </summary>
    public static bool CheckMoveRules(int selectedId, float VecX, float VecY, int destroyId)
    {
        if (selectedId < 0 || selectedId >= ChessManager.ChessArray.Length) return false;

        int targetLogX = ToolManager.ChangeToLineX(VecX);
        int targetLogY = ToolManager.ChangeToLineY(VecY);
        if (!InBoard(targetLogX, targetLogY)) return false;

        List<RTUnit> units = FromChessArray();
        RTUnit self = null;
        for (int i = 0; i < units.Count; i++)
        {
            if (units[i].Id == selectedId && !units[i].Dead) { self = units[i]; break; }
        }
        if (self == null) return false;

        List<Vector2Int> targets = Targets(units, self);
        for (int i = 0; i < targets.Count; i++)
        {
            if (targets[i].x == targetLogX && targets[i].y == targetLogY) return true;
        }
        return false;
    }
}
