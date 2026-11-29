using SocketGameProtocol;
using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;
using System.IO;

/// <summary>
/// 网络层管理器：负责 socket 连接、发送、接收。
/// 接收回调在非主线程执行，通过 GameFace 队列转发到主线程。
///
/// ★2026-11-21 重写（修"登录卡住 + 幽灵连接 + 互踢战争"）：
///   1. 纪元号(epoch)守卫：每次连接生命周期 +1，ConnectCallback/ReceiveCallback/
///      心跳/看门狗全部携带自己的纪元，过期的回调一律先 Close 掉自己的 socket 再退出。
///      —— 修复"过期回调直接 return，socket 既不收发也永不关闭"的幽灵连接
///         （服务端日志表现为：已连接 → 不登录不心跳 → 30秒软断线 → 60秒Close）。
///   2. 发送队列：连接未就绪时数据包不再静默丢弃，进队列（上限32条），
///      连接成功后按顺序补发。 —— 修复"登录包被丢 → UI 永远等响应 → 登录卡住"。
///   3. AttemptReconnect：候选 socket 连上后再次校验（被踢/主动断开/纪元过期），
///      不匹配就立即 Close 候选并退出，不再把废连接挂到 soc 上。
///   4. 心跳发送按"捕获时刻的 socket"发送并校验，不再跨生命周期误发。
///   5. 保留 2026-11-18 的修复：局部 Socket 传回调、sendLock 循环写完整包、
///      manualClosed 被踢不自动重连、重连成功才替换 soc。
/// </summary>
public class ClientManager : BaseManager
{
    public ClientManager(GameFace face) : base(face) { }

    // ── 线程同步 ──
    private readonly object socketLock = new object();
    private readonly object sendLock = new object();
    private readonly object queueLock = new object();

    private Socket soc;
    private Message msg;
    private volatile bool manualClosed = false;   // 主动断开/被踢：禁止自动重连

    // ★纪元号：每次新建连接 +1。回调携带发起时的纪元，不匹配即过期。
    private int epoch = 0;

    // ★发送队列：连接未就绪时暂存，连接成功后补发（登录包不再被静默丢弃）
    private readonly List<MainPack> pendingSends = new List<MainPack>();
    private const int MAX_PENDING_SENDS = 32;

    // ★心跳定时器（5秒一次；服务端30秒超时）
    private Timer heartbeatTimer;
    private const int HEARTBEAT_INTERVAL_MS = 5000;

    // ★重连状态
    private volatile bool isReconnecting = false;
    private Timer reconnectTimer;
    private const int RECONNECT_INTERVAL_MS = 5000;  // 每5秒尝试重连

    // ★存储登录凭据用于重连（内存中，不持久化）
    private string savedUsername;
    private string savedPassword;
    private volatile bool isConnecting = false;   // 异步连接进行中

    // ★服务器IP列表 — txt里用逗号或换行分隔多个地址，连接时依次尝试
    private readonly List<string> serverIPs = new List<string>();
    private int currentIPIndex = 0;

    /// <summary>一次连接尝试的上下文：Socket + 轮次号 + 纪元，过期回调能安全收尾。</summary>
    private class ConnectAttempt
    {
        public Socket Socket;
        public int Index;
        public int Epoch;
        public ConnectAttempt(Socket socket, int index, int epoch)
        {
            Socket = socket;
            Index = index;
            Epoch = epoch;
        }
    }

    public override void OnInit()
    {
        base.OnInit();
        msg = new Message();
        SocketInit();
    }

    public override void OnDistory()
    {
        base.OnDistory();
        heartbeatTimer?.Dispose();
        reconnectTimer?.Dispose();
        Disconnect();
    }

    /// <summary>
    /// 异步连接 + 多IP依次尝试。
    /// 每次尝试用新的局部 Socket；6秒看门狗兜底；过期回调自带 Close。
    /// </summary>
    public void SocketInit()
    {
        if (serverIPs.Count == 0) LoadServerIPs();
        if (serverIPs.Count == 0)
        {
            Debug.LogError("[ClientManager] 没有可用的服务器地址。");
            return;
        }

        int myIndex = currentIPIndex % serverIPs.Count;
        string ip = serverIPs[myIndex];

        manualClosed = false;
        Socket attemptSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

        lock (socketLock)
        {
            epoch++;   // ★新连接生命周期开始
            // 关掉旧 socket，但不触发重连（新连接马上接管）
            if (soc != null)
            {
                try { soc.Close(); } catch { }
            }
            soc = attemptSocket;
            msg = new Message();
        }

        try
        {
            isConnecting = true;
            Debug.Log($"[ClientManager] 连接 {ip}:8090（第 {myIndex + 1}/{serverIPs.Count} 个地址）");
            attemptSocket.BeginConnect(ip, 8090, ConnectCallback, new ConnectAttempt(attemptSocket, myIndex, epoch));

            // 6秒超时看门狗：只关闭本次 attemptSocket，绝不碰字段 soc
            var watchTimer = new Timer(_ =>
            {
                try
                {
                    bool isCurrent;
                    int curEpoch;
                    lock (socketLock) { isCurrent = (soc == attemptSocket); curEpoch = epoch; }

                    if (isCurrent && curEpoch == epoch && isConnecting
                        && currentIPIndex == myIndex && !attemptSocket.Connected)
                    {
                        try { attemptSocket.Close(); } catch { }
                        OnConnectFailed(myIndex, "连接超时（6秒）");
                    }
                }
                catch { }
            }, null, 6000, Timeout.Infinite);
        }
        catch (Exception e)
        {
            OnConnectFailed(myIndex, "发起失败: " + e.Message);
        }
    }

    /// <summary>异步连接回调（socket 后台线程）。过期一律 Close 自己的 socket。</summary>
    private void ConnectCallback(IAsyncResult ar)
    {
        ConnectAttempt attempt = ar.AsyncState as ConnectAttempt;
        if (attempt == null) return;

        int myIndex = attempt.Index;
        try
        {
            attempt.Socket.EndConnect(ar);
        }
        catch (Exception e)
        {
            // 连接失败/被取消（socket被后来者关闭）：过期或当前都可能，统一走失败出口
            if (!manualClosed && attempt.Epoch == Volatile.Read(ref epoch))
                OnConnectFailed(myIndex, e.Message);
            else
                SafeClose(attempt.Socket);   // ★过期回调：关掉自己的socket，防幽灵
            return;
        }

        // ★过期校验：纪元不一致或已不是当前 socket → 关掉自己并退出（防幽灵连接）
        bool isCurrent;
        lock (socketLock) isCurrent = (soc == attempt.Socket);
        if (!isCurrent || myIndex != currentIPIndex || attempt.Epoch != Volatile.Read(ref epoch))
        {
            SafeClose(attempt.Socket);
            return;
        }

        isConnecting = false;
        Debug.Log($"[ClientManager] 服务器连接成功: {serverIPs[myIndex]}");
        // ★修复登录卡死：手动重连路径连上后同样退出重连态（与 Reconnect() 双保险）
        StopReconnect();
        face.OnReconnectSuccess();
        StartReceive(attempt.Socket);
        StartHeartbeat();
        FlushPendingSends(attempt.Socket);   // ★补发连接未就绪期间暂存的包（登录包）
    }

    /// <summary>连接失败统一出口（幂等）：切下一个IP，全部失败才放弃。</summary>
    private void OnConnectFailed(int myIndex, string reason)
    {
        if (manualClosed) return;
        if (!isConnecting || myIndex != currentIPIndex) return;
        isConnecting = false;

        Debug.LogError($"[ClientManager] 连接 {serverIPs[myIndex]} 失败: {reason}");

        currentIPIndex = myIndex + 1;
        if (currentIPIndex >= serverIPs.Count)
        {
            Debug.LogError("[ClientManager] 所有服务器地址均连接失败，请检查 server_ip.txt 和服务器是否启动");
            currentIPIndex = 0;
            return;
        }
        SocketInit();
    }

    /// <summary>主动重建连接（在登录界面重新登录时使用）。</summary>
    public void Reconnect()
    {
        Debug.Log("[ClientManager] 重连服务器...");
        // ★修复登录卡死：手动重连前必须退出自动重连状态。
        //   否则 GameFace.IsReconnecting 保持 true，Send() 会静默丢弃所有请求，
        //   LoginUIControl 发出的登录包永远收不到响应 → 卡在"登录中..."。
        StopReconnect();
        face.OnReconnectSuccess();   // 复位 GameFace.IsReconnecting 并隐藏遮罩

        manualClosed = false;
        isConnecting = false;
        CloseSocket();
        lock (socketLock) msg = new Message();
        SocketInit();
    }

    private void StartReceive(Socket socket)
    {
        try
        {
            if (manualClosed || socket == null || !socket.Connected) return;

            Message buffer;
            lock (socketLock)
            {
                if (soc != socket) return;
                if (msg == null) msg = new Message();
                buffer = msg;
            }

            socket.BeginReceive(buffer.Buffer, buffer.StartIndex, buffer.Remsize,
                SocketFlags.None, ReceiveCallback, socket);
        }
        catch (Exception e)
        {
            Debug.LogError("StartReceive 异常: " + e.Message);
        }
    }

    private void ReceiveCallback(IAsyncResult ar)
    {
        Socket socket = ar.AsyncState as Socket;
        try
        {
            if (manualClosed || socket == null) return;

            lock (socketLock)
            {
                if (soc != socket) return;   // 旧连接的过期回调
            }

            if (!socket.Connected) return;

            int len = socket.EndReceive(ar);
            if (len == 0)
            {
                Debug.LogWarning("[ClientManager] 服务器断开连接，启动重连...");
                if (!manualClosed) StartReconnect();
                return;
            }

            Message buffer;
            lock (socketLock)
            {
                if (msg == null) msg = new Message();
                buffer = msg;
            }
            buffer.ReadBuffer(len, HandleResponse);

            StartReceive(socket);
        }
        catch (Exception e)
        {
            if (manualClosed) return;
            Debug.LogError("ReceiveCallback 异常: " + e.Message);
            StartReconnect();
        }
    }

    private void HandleResponse(MainPack mainPack)
    {
        face.HandleResponse(mainPack);
    }

    public void Send(MainPack mainPack)
    {
        if (isReconnecting)
        {
            Debug.LogWarning("[ClientManager] 重连中，包进队列等待补发");
            Enqueue(mainPack);
            return;
        }

        Socket target;
        lock (socketLock) target = soc;

        if (target == null || !target.Connected)
        {
            // ★不再静默丢弃：进队列，连接成功后补发
            Enqueue(mainPack);

            if (isConnecting)
            {
                Debug.Log("[ClientManager] 正在连接服务器，包已入队（共" + PendingCount() + "条），连接成功后自动补发");
                return;
            }

            Debug.Log("[ClientManager] 连接失效，自动重建连接，包已入队待补发");
            lock (socketLock)
            {
                if (msg == null) msg = new Message();
            }
            SocketInit();
            return;
        }

        try
        {
            SendAll(target, Message.PackData(mainPack));
        }
        catch (Exception e)
        {
            Debug.LogError("Send 异常: " + e.Message);
            Enqueue(mainPack);   // ★发送失败的包也进队列，重连后补发
            if (!manualClosed && !isReconnecting) StartReconnect();
        }
    }

    // ════════════════════════════════════════════════════════════════
    //  ★发送队列
    // ════════════════════════════════════════════════════════════════

    private void Enqueue(MainPack pack)
    {
        lock (queueLock)
        {
            if (pendingSends.Count >= MAX_PENDING_SENDS)
            {
                pendingSends.RemoveAt(0);   // 挤掉最老的，保住最新的
            }
            pendingSends.Add(pack);
        }
    }

    private int PendingCount()
    {
        lock (queueLock) return pendingSends.Count;
    }

    /// <summary>连接成功后按顺序补发队列里的包（在 socket 后台线程执行，SendAll 线程安全）。</summary>
    private void FlushPendingSends(Socket socket)
    {
        List<MainPack> toSend;
        lock (queueLock)
        {
            if (pendingSends.Count == 0) return;
            toSend = new List<MainPack>(pendingSends);
            pendingSends.Clear();
        }

        Debug.Log($"[ClientManager] 连接就绪，补发队列中的 {toSend.Count} 个包");
        foreach (var pack in toSend)
        {
            try
            {
                SendAll(socket, Message.PackData(pack));
            }
            catch (Exception e)
            {
                Debug.LogError("补发异常: " + e.Message);
                Enqueue(pack);   // 失败的放回去，等下次重连
                StartReconnect();
                return;
            }
        }
    }

    /// <summary>把 data 完整写入 socket（处理部分发送）。</summary>
    private void SendAll(Socket target, byte[] data)
    {
        if (target == null) throw new InvalidOperationException("socket 为空");

        lock (sendLock)
        {
            int sent = 0;
            while (sent < data.Length)
            {
                int n = target.Send(data, sent, data.Length - sent, SocketFlags.None);
                if (n <= 0) throw new SocketException((int)SocketError.ConnectionReset);
                sent += n;
            }
        }
    }

    public bool IsConnected()
    {
        Socket s;
        lock (socketLock) s = soc;
        return s != null && s.Connected;
    }

    // ════════════════════════════════════════════════════════════════
    //  TCP 心跳
    // ════════════════════════════════════════════════════════════════

    private void StartHeartbeat()
    {
        heartbeatTimer?.Dispose();
        heartbeatTimer = new Timer(_ => SendHeartBeat(), null, HEARTBEAT_INTERVAL_MS, HEARTBEAT_INTERVAL_MS);
        Debug.Log($"[ClientManager] 心跳定时器已启动（每{HEARTBEAT_INTERVAL_MS / 1000}秒）");
    }

    private void SendHeartBeat()
    {
        if (manualClosed) return;

        Socket target;
        lock (socketLock) target = soc;

        if (target == null || !target.Connected)
        {
            if (!isReconnecting) StartReconnect();
            return;
        }

        try
        {
            MainPack heartPack = new MainPack();
            heartPack.Actioncode = ActionCode.ActionNone;
            heartPack.Requestcode = RequestCode.RequestNone;
            // Protobuf v3 不序列化默认值：Returncode 设非零，保证包体非空
            heartPack.Returncode = ReturnCode.Fail;

            SendAll(target, Message.PackData(heartPack));
        }
        catch (Exception)
        {
            if (!isReconnecting) StartReconnect();
        }
    }

    // ════════════════════════════════════════════════════════════════
    //  自动重连
    // ════════════════════════════════════════════════════════════════

    public void SaveCredentials(string username, string password)
    {
        savedUsername = username;
        savedPassword = password;
    }

    public void ClearCredentials()
    {
        savedUsername = null;
        savedPassword = null;
        Debug.Log("[ClientManager] 凭据已清除");
    }

    /// <summary>主动断开（被踢时用），不触发自动重连。</summary>
    public void Disconnect()
    {
        manualClosed = true;
        isReconnecting = false;
        isConnecting = false;

        reconnectTimer?.Dispose();
        reconnectTimer = null;
        heartbeatTimer?.Dispose();
        heartbeatTimer = null;

        CloseSocket();
        lock (socketLock)
        {
            msg = null;
            epoch++;   // ★终止当前生命周期：在途回调全部过期并自关socket
        }
        lock (queueLock) pendingSends.Clear();   // 被踢/登出场景：丢弃待发队列（防旧包打到新会话）

        Debug.Log("[ClientManager] 已断开连接（不触发自动重连）");
    }

    public bool IsReconnecting { get { return isReconnecting; } }

    private void StartReconnect()
    {
        if (manualClosed) return;
        if (isReconnecting) return;
        isReconnecting = true;

        // GameFace 内部只设置标志位，由 Update 在主线程显示遮罩，后台线程调用安全
        face.OnReconnectStart();

        heartbeatTimer?.Dispose();
        heartbeatTimer = null;

        reconnectTimer?.Dispose();
        reconnectTimer = new Timer(_ => AttemptReconnect(), null, 1000, RECONNECT_INTERVAL_MS);
        Debug.Log("[ClientManager] 重连定时器已启动（每5秒尝试）");
    }

    /// <summary>尝试重连（后台定时器线程）。候选 Socket 连上并通过校验后才替换 soc。</summary>
    private void AttemptReconnect()
    {
        if (manualClosed || !isReconnecting) return;
        if (isConnecting) return;
        if (serverIPs.Count == 0) LoadServerIPs();
        if (serverIPs.Count == 0) return;

        isConnecting = true;
        Debug.Log("[ClientManager] 尝试重连服务器...");

        Socket connectedSocket = null;
        int connectedIndex = -1;
        int myEpoch = Volatile.Read(ref epoch);

        for (int tryCount = 0; tryCount < serverIPs.Count; tryCount++)
        {
            if (manualClosed || !isReconnecting || myEpoch != Volatile.Read(ref epoch))
            {
                isConnecting = false;
                return;
            }

            int idx = (currentIPIndex + tryCount) % serverIPs.Count;
            string ip = serverIPs[idx];
            Socket candidate = null;

            try
            {
                candidate = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                Debug.Log($"[ClientManager] 重连 {ip}:8090 ...");

                var ar = candidate.BeginConnect(ip, 8090, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(3000))
                {
                    Debug.LogWarning($"[ClientManager] 重连 {ip} 超时(3秒)，试下一个地址");
                    SafeClose(candidate);
                    continue;
                }

                candidate.EndConnect(ar);

                // ★连上后再次校验：这期间可能被踢/主动断开/生命周期变更
                if (manualClosed || !isReconnecting || myEpoch != Volatile.Read(ref epoch))
                {
                    Debug.Log("[ClientManager] 重连中途状态变更（被踢/主动断开），关闭候选socket");
                    SafeClose(candidate);
                    isConnecting = false;
                    return;
                }

                connectedSocket = candidate;
                connectedIndex = idx;
                break;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[ClientManager] 重连 {ip} 失败: {e.Message}");
                SafeClose(candidate);
            }
        }

        if (connectedSocket == null || !connectedSocket.Connected)
        {
            isConnecting = false;
            Debug.LogWarning("[ClientManager] 所有地址重连失败，5秒后重试...");
            return;
        }

        // 连上之后再替换 soc，未连上的候选不会污染当前连接
        lock (socketLock)
        {
            if (soc != null)
            {
                try { soc.Close(); } catch { }
            }
            soc = connectedSocket;
            msg = new Message();
        }

        currentIPIndex = connectedIndex;
        isConnecting = false;

        Debug.Log("[ClientManager] TCP重连成功，开始重新登录...");
        StartReceive(connectedSocket);
        StartHeartbeat();
        FlushPendingSends(connectedSocket);

        if (!string.IsNullOrEmpty(savedUsername) && !string.IsNullOrEmpty(savedPassword))
        {
            MainPack loginPack = new MainPack();
            loginPack.Requestcode = RequestCode.User;
            loginPack.Actioncode = ActionCode.Login;
            loginPack.Loginpack = new LoginPack
            {
                Username = savedUsername,
                Password = savedPassword
            };

            try
            {
                // 重连登录包需要绕过 isReconnecting 的 Send 拦截，直接写 socket
                SendAll(connectedSocket, Message.PackData(loginPack));
            }
            catch (Exception e)
            {
                Debug.LogError("[ClientManager] 重连登录包发送失败: " + e.Message);
            }
            // 登录成功响应由 GameFace.ProcessResponse 调用 OnReconnectSuccess
        }
        else
        {
            StopReconnect();
            face.OnReconnectSuccess();
        }
    }

    /// <summary>解析 server_ip.txt：逗号/换行分隔，# 开头是备注，空行忽略。</summary>
    private void LoadServerIPs()
    {
        serverIPs.Clear();
        string path = Path.Combine(Application.streamingAssetsPath, "server_ip.txt");
        if (File.Exists(path))
        {
            string[] parts = File.ReadAllText(path)
                .Split(new[] { ',', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in parts)
            {
                string ip = raw.Trim();
                if (ip.Length == 0 || ip.StartsWith("#")) continue;
                serverIPs.Add(ip);
            }
        }
        if (serverIPs.Count == 0) serverIPs.Add("127.0.0.1");
        Debug.Log($"[ClientManager] 服务器地址列表（{serverIPs.Count}个）: {string.Join(" → ", serverIPs.ToArray())}");
    }

    /// <summary>停止重连（重连成功后调用）。</summary>
    public void StopReconnect()
    {
        isReconnecting = false;
        reconnectTimer?.Dispose();
        reconnectTimer = null;
        isConnecting = false;
        Debug.Log("[ClientManager] 重连结束");
    }

    private void CloseSocket()
    {
        Socket s;
        lock (socketLock)
        {
            s = soc;
            soc = null;
        }

        SafeClose(s);
    }

    /// <summary>安全关闭 socket（绝不抛异常）。</summary>
    private static void SafeClose(Socket s)
    {
        if (s == null) return;
        try
        {
            if (s.Connected)
            {
                try { s.Shutdown(SocketShutdown.Both); } catch { }
            }
            s.Close();
        }
        catch (Exception e)
        {
            Debug.LogError("Close 异常: " + e.Message);
        }
    }
}
