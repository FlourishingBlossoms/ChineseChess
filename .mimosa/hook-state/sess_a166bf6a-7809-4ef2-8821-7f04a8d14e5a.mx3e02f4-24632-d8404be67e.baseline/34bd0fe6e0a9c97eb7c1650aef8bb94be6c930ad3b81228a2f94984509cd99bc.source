using SocketGameProtocol;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 请求管理器：根据 (RequestCode, ActionCode) 将响应路由到对应的 BaseRequest。
/// 每个 BaseRequest 在 Awake 时注册，在 OnDestroy 时注销。
///
/// ★修复：只用 ActionCode 做 key 会冲突
///   房间列表（Room, QueryRoom）与对局记录（Game, QueryRoom）共用 QueryRoom，
///   后注册的 RoomRequest 会覆盖 GameRecordRequest，导致"历史记录"入口收不到响应。
///   现改为 (RequestCode, ActionCode) 复合键。
///
/// ★保留：缓冲无处理器的响应（GameOver 在加载界面到达时 GameRequest 还没注册）
/// ★保留：RemoveRequest 实例比对，防止场景重载时旧实例误删新注册
/// </summary>
public class RequestManager : BaseManager
{
    public RequestManager(GameFace face) : base(face) { }

    private Dictionary<(RequestCode, ActionCode), BaseRequest> requestDict =
        new Dictionary<(RequestCode, ActionCode), BaseRequest>();

    // ★缓冲列表，存尚未有处理器的响应（最多保留30秒）
    private readonly List<PendingResponse> pendingResponses = new List<PendingResponse>();
    private const float PENDING_TIMEOUT = 30f; // 超时自动丢弃

    private class PendingResponse
    {
        public MainPack Pack;
        public float Timestamp;
    }

    public void AddRequest(BaseRequest request)
    {
        var key = (request.getRequestCode, request.getActionCode);

        if (requestDict.ContainsKey(key))
        {
            Debug.LogWarning($"Request {key.Item1}/{key.Item2} 已注册，覆盖旧请求");
            requestDict[key] = request;
        }
        else
        {
            requestDict.Add(key, request);
        }

        // ★重放所有等待此 (RequestCode, ActionCode) 的缓冲响应
        for (int i = pendingResponses.Count - 1; i >= 0; i--)
        {
            MainPack pack = pendingResponses[i].Pack;
            if (pack.Requestcode == key.Item1 && pack.Actioncode == key.Item2)
            {
                Debug.Log($"[RequestManager] 重放缓冲响应: {key.Item1}/{key.Item2}（等待了 {Time.realtimeSinceStartup - pendingResponses[i].Timestamp:F1f}s）");
                request.OnResponse(pack);
                pendingResponses.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// 注销请求，只删自己（实例比对）。
    /// 场景重载时旧实例的 OnDestroy 不会删掉新实例的注册。
    /// </summary>
    public void RemoveRequest(RequestCode requestCode, ActionCode actionCode, BaseRequest request)
    {
        var key = (requestCode, actionCode);
        if (requestDict.TryGetValue(key, out BaseRequest current))
        {
            if (current == request)
            {
                requestDict.Remove(key);
            }
            // else: 字典里存的已经是新实例了，不删
        }
    }

    /// <summary>
    /// 根据 (RequestCode, ActionCode) 分发响应；无处理器时缓冲而非丢弃。
    /// </summary>
    public void HandleResponse(MainPack mainPack)
    {
        if (mainPack == null)
        {
            Debug.LogWarning("HandleResponse: mainPack 为空");
            return;
        }

        var key = (mainPack.Requestcode, mainPack.Actioncode);
        if (requestDict.TryGetValue(key, out BaseRequest request))
        {
            request.OnResponse(mainPack);
        }
        else
        {
            // ★缓冲：等处理器注册后重放（典型场景：GameOver 在加载界面到达，GameRequest 还没注册）
            pendingResponses.Add(new PendingResponse { Pack = mainPack, Timestamp = Time.realtimeSinceStartup });
            Debug.LogWarning($"[RequestManager] Request {key.Item1}/{key.Item2} 暂无处理器，已缓冲（共{pendingResponses.Count}个待处理）");
        }
    }

    /// <summary>清理超时的缓冲响应，在 Update 中调用</summary>
    public void UpdatePending()
    {
        if (pendingResponses.Count == 0) return;
        float now = Time.realtimeSinceStartup;
        for (int i = pendingResponses.Count - 1; i >= 0; i--)
        {
            if (now - pendingResponses[i].Timestamp > PENDING_TIMEOUT)
            {
                Debug.LogWarning($"[RequestManager] 丢弃超时缓冲响应: {pendingResponses[i].Pack.Requestcode}/{pendingResponses[i].Pack.Actioncode}");
                pendingResponses.RemoveAt(i);
            }
        }
    }
}
