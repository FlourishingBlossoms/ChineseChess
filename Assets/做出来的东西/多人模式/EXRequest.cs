/* ════════════════════════════════════════════════════════════════════
 *  EXRequest.cs  —  EX 联机请求封装（2026-11-30，方案A：动作转发+统一时钟）
 * ════════════════════════════════════════════════════════════════════
 *
 *  【职责】
 *      封装 EX 多人联机的四类网络交互（全部走 RequestCode.Game）：
 *      1. Exsync —— SNTP式时间探测（客户端发 t0，服务端回 t1，客户端算偏移）
 *      2. Exbegin —— 请求开局对表（服务端对每个房间只定一次 T0=now+3s 并广播）
 *      3. Exaction —— 走子/部署动作上报（服务端定序后广播双方，含发起者自己）
 *      4. Exend —— 对局结束上报（吃将/材料结算；断线判负走既有 GameOver 通道）
 *
 *  【数据流】
 *      RTGameController 调用 SendXxx()
 *        → GameFace.Send() → TCP → 服务端 GameController.Exxxx()
 *        → 广播/回传 → GameFace 响应队列（主线程）→ RequestManager
 *        → 本类 OnResponse() → OnResponseCallback → RTGameController.OnEXResponse()
 *
 *  【挂载方式】
 *      不需要手动挂载。RTGameController 在联机模式 Awake 中
 *      AddComponent<EXRequest>()（与经典模式 GameRequest 的做法一致）。
 * ════════════════════════════════════════════════════════════════════ */

using System;
using SocketGameProtocol;
using UnityEngine;

public class EXRequest : BaseRequest
{
    // EX 联机需要注册的 ActionCode（含 GameOver：复用经典断线判负通道）
    private static readonly ActionCode[] EX_ACTIONS = {
        ActionCode.Exbegin,
        ActionCode.Exsync,
        ActionCode.Exaction,
        ActionCode.Exend,
        ActionCode.GameOver,   // 对局中对手断线时服务端走此通道通知判负
    };

    /// <summary>静态入口：RTGameController 联机模式下直接使用</summary>
    public static EXRequest Instance { get; private set; }

    public override void Awake()
    {
        requestcode = RequestCode.Game;
        face = GameFace.instance;
        if (face == null)
        {
            Debug.LogError("[EXRequest] GameFace.instance 为 null！EX 联机需要 GameFace。");
            return;
        }

        foreach (ActionCode ac in EX_ACTIONS)
        {
            actioncode = ac;
            face.AddRequest(this);
        }
        Instance = this;
        Debug.Log("[EXRequest] 已注册 EX 联机 ActionCode（Exbegin/Exsync/Exaction/Exend/GameOver）");
    }

    public override void OnDestroy()
    {
        if (face != null)
        {
            foreach (ActionCode ac in EX_ACTIONS)
            {
                face.RemoveRequest(requestcode, ac, this);
            }
        }
        if (Instance == this) Instance = null;
        OnResponseCallback = null;
    }

    public override void OnResponse(MainPack mainPack)
    {
        OnResponseCallback?.Invoke(mainPack);
    }

    // ════════════════════════════════════════════════════════════════
    //  发送方法
    // ════════════════════════════════════════════════════════════════

    /// <summary>SNTP式时间探测：客户端填本地发送时刻 t0，服务端回填 t1</summary>
    public void SendEXSyncProbe()
    {
        MainPack pack = new MainPack
        {
            Requestcode = RequestCode.Game,
            Actioncode = ActionCode.Exsync,
            Exsyncpack = new EXSyncPack
            {
                ClientSendTicks = DateTime.Now.Ticks
            }
        };
        Send(pack);
    }

    /// <summary>请求开局对表（服务端对本房间只定一次 T0=now+3s 并广播双方）</summary>
    public void SendEXBeginRequest()
    {
        MainPack pack = new MainPack
        {
            Requestcode = RequestCode.Game,
            Actioncode = ActionCode.Exbegin,
            Exbeginpack = new EXBeginPack()
        };
        Debug.Log("[EXRequest] 请求开局对表（EXBegin）");
        Send(pack);
    }

    /// <summary>上报走子动作（tx/ty 为逻辑坐标；side: 1=红 2=黑）</summary>
    public void SendEXMove(int fromId, int tx, int ty, int side)
    {
        MainPack pack = new MainPack
        {
            Requestcode = RequestCode.Game,
            Actioncode = ActionCode.Exaction,
            Exactionpack = new EXActionPack
            {
                Seq = 0,          // 服务端定序，客户端上报时忽略
                Side = side,
                Type = 0,         // 0=走子
                FromId = fromId,
                Tx = tx,
                Ty = ty,
                Card = -1
            }
        };
        Debug.Log($"[EXRequest] 上报走子: 棋子{fromId} → ({tx},{ty}) side={side}");
        Send(pack);
    }

    /// <summary>上报部署动作（card: 0车1马2炮3象4士5卒；tx/ty 为逻辑坐标）</summary>
    public void SendEXDeploy(int card, int tx, int ty, int side)
    {
        MainPack pack = new MainPack
        {
            Requestcode = RequestCode.Game,
            Actioncode = ActionCode.Exaction,
            Exactionpack = new EXActionPack
            {
                Seq = 0,
                Side = side,
                Type = 1,         // 1=部署
                FromId = -1,
                Tx = tx,
                Ty = ty,
                Card = card
            }
        };
        Debug.Log($"[EXRequest] 上报部署: 卡槽{card} → ({tx},{ty}) side={side}");
        Send(pack);
    }

    /// <summary>上报对局结束（winner: 1红 2黑；reason: 0吃将 2材料结算）</summary>
    public void SendEXEnd(int winner, int reason)
    {
        MainPack pack = new MainPack
        {
            Requestcode = RequestCode.Game,
            Actioncode = ActionCode.Exend,
            Expendpack = new EXEndPack
            {
                Winner = winner,
                Reason = reason
            }
        };
        Debug.Log($"[EXRequest] 上报对局结束: winner={winner} reason={reason}");
        Send(pack);
    }
}
