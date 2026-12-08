using System;
using System.Collections.Generic;
using SocketGameProtocol;
using Surver.Surver;

namespace Surver.Room
{
    // ════════════════════════════════════════════════════════════════
    //  RoomManager —— 房间管理器 (v2)
    // ════════════════════════════════════════════════════════════════
    //
    //  【v2 变更说明】
    //      1. Room 内部类新增 HostReady / GuestReady 字段
    //      2. ToPack() 输出 host_ready / guest_ready
    //      3. 新增 SetReady() 方法 —— 设置玩家准备状态
    //      4. 新增 CheckAllReady() 方法 —— 检查双方是否都准备
    //
    //  【职责】
    //      管理所有房间的创建、加入、离开、查询、准备。
    //      每个房间最多2人(房主+加入者)。
    //
    //  【线程安全】
    //      所有方法都加了 lock(roomsLock)，因为多个 Client 线程会同时访问。
    //
    //  【房间ID分配】
    //      从1开始递增，永不复用。nextRoomId 原子递增。
    //
    //  【房间生命周期】
    //      创建 → 等待中(status=0) → 双人满 → 双方准备 → 游戏中(status=1) → 结束(status=2)
    //      房主离开 → 房间销毁
    //      加入者离开 → 房间回到等待中，重置准备状态
    //
    //  【调用关系】
    //      RoomController → RoomManager → Room (内部类)
    // ════════════════════════════════════════════════════════════════
    internal class RoomManager
    {
        // ── 房间状态常量 ──
        public const int STATUS_WAITING = 0;   // 等待对手加入
        public const int STATUS_PLAYING = 1;   // 游戏进行中
        public const int STATUS_ENDED = 2;     // 游戏已结束

        // ── 走棋记录中"悔棋"这一步的 ChessId ──
        // 记录格式与普通走棋相同（7 个数字），只以这个编号区分：
        //   棋子编号 >= 0 正常走棋；-1 超时跳过；-2 悔棋。
        // 回放与断线重连重建棋盘时，遇到 -2 表示"这一步与它前面的走法抵消"。
        public const int UNDO_MOVE_ID = -2;

        // ── 房间存储 ──
        private readonly Dictionary<int, Room> rooms = new Dictionary<int, Room>();
        private readonly object roomsLock = new object();
        private int nextRoomId = 1;

        // ════════════════════════════════════════════════════════════════
        //  Room —— 内部类，描述一个房间 (v2: 新增准备状态)
        // ════════════════════════════════════════════════════════════════
        internal class Room
        {
            public int RoomId;
            public string RoomName;
            public Client Host;       // 房主(红方)
            public Client Guest;      // 加入者(黑方)，null表示无人
            public int Status;

            // ★v2 新增：准备状态
            public bool HostReady;
            public bool GuestReady;

            // ★2026-11-30 房间配置（房间配置界面写入）：0=经典, 1=EX
            public int Mode;
            public bool FillAI;
            public bool AllowUndo;

            // ★2026-11-30 EX 联机：统一时钟与动作序号
            public long T0Ticks;        // 开局统一时刻（DateTime.Now.Ticks），首个 EXBegin 请求时确定
            public bool T0Set;          // T0 是否已确定
            public int ExSeq;           // EX 动作定序号（服务端递增）

            // ★修复：防止对局记录重复保存（双方都可能发GameOver）
            public bool RecordSaved = false;
            // ★并发保护：两个 socket 回调线程可能同时进入 GameOver，检查-置位必须原子化
            public readonly object RecordLock = new object();
            // ★EX动作日志同样要防重复保存
            public bool ExRecordSaved = false;

            // ★新增：对局记录 — 走棋序列 + 开始时间
            private readonly List<string> moveList = new List<string>();
            private readonly List<string> exActionList = new List<string>();
            public System.DateTime StartTime { get; private set; } = System.DateTime.Now;

            private void AddMoveUnsafe(MovePack move)
            {
                moveList.Add($"{move.FromX},{move.FromY},{move.ToX},{move.ToY},{move.ChessId},{move.CaptureId},{move.PlayerColor}");
            }

            private static string EXActionEntry(EXActionPack a)
            {
                return $"EX:{a.Type},{a.Side},{a.FromId},{a.Tx},{a.Ty},{a.Card}";
            }

            /// <summary>
            /// ★2026-12-06 距开局时刻 T0 已经过的整秒数（给重连恢复记录动作用）。
            /// T0 尚未确定（还没对表）时返回 0，避免算出负数。
            /// </summary>
            public int EXElapsedSeconds()
            {
                if (!T0Set || T0Ticks == 0) return 0;
                long elapsedTicks = System.DateTime.Now.Ticks - T0Ticks;
                return elapsedTicks <= 0 ? 0 : (int)(elapsedTicks / System.TimeSpan.TicksPerSecond);
            }

            /// <summary>
            /// ★2026-12-06 重连恢复用的动作时间表：每项 = "已过秒数:序号:类型,阵营,棋子id,目标列,目标行,卡槽"。
            /// 与 exActionList 分开存：落库格式要保持兼容（客户端回放按旧格式解析），这里多带"发生时刻"，
            /// 重连方才能把军饷/冷却按时间轴重算到正确状态。
            /// </summary>
            private readonly List<string> exResyncActions = new List<string>();

            /// <summary>记录一步走棋（从MovePack提取6个字段，用逗号拼接）</summary>
            public void AddMove(MovePack move)
            {
                lock (RecordLock) AddMoveUnsafe(move);
            }

            /// <summary>★EX联机：记录一条 EX 动作（走子/部署），用于棋谱落库与断线重连恢复</summary>
            public void AddEXAction(EXActionPack a)
            {
                lock (RecordLock) exActionList.Add(EXActionEntry(a));
            }

            /// <summary>
            /// ★2026-12-06 重连恢复：记下一条已定序动作的发生时刻（已过整秒数）。
            /// elapsedSec = 动作被服务端定序时，距开局时刻 T0 已经过的秒数（未开局/取不到时记 0）。
            /// </summary>
            public void AddEXResyncAction(EXActionPack a, int elapsedSec)
            {
                lock (RecordLock)
                {
                    exResyncActions.Add($"{elapsedSec}:{a.Seq}:{a.Type},{a.Side},{a.FromId},{a.Tx},{a.Ty},{a.Card}");
                }
            }

            /// <summary>
            /// ★2026-12-06 EX 断线重连：把开局时刻和到目前为止的全部 EX 动作打成一个字符串，
            /// 下发给重连方。格式：T0ticks|已过秒数:序号:类型,阵营,棋子id,目标列,目标行,卡槽;...
            /// 重连方按时间轴重放：棋盘/军饷/冷却会与对端一致，计时用 T0 对齐。
            /// </summary>
            public string GetEXResyncString()
            {
                lock (RecordLock)
                {
                    return T0Ticks + "|" + string.Join(";", exResyncActions);
                }
            }

            /// <summary>获取走棋序列字符串（分号分隔）</summary>
            public string GetMoveListString()
            {
                lock (RecordLock) return string.Join(";", moveList);
            }

            /// <summary>★EX联机：获取 EX 动作日志字符串（分号分隔，落库用；格式与客户端回放解析保持兼容）</summary>
            public string GetEXLogString()
            {
                lock (RecordLock) return string.Join(";", exActionList);
            }

            /// <summary>重置对局记录（再来一局或新对局开始时调用）</summary>
            public void ResetRecord()
            {
                lock (RecordLock)
                {
                    moveList.Clear();
                    exActionList.Clear();
                    exResyncActions.Clear();
                    RecordSaved = false;  // ★修复：重置保存标志（加锁，避免与结算线程竞态）
                    ExRecordSaved = false;
                }
                StartTime = System.DateTime.Now;
                // ★EX：新一局重置定序号与 T0（重新对表）
                ExSeq = 0;
                T0Set = false;
                T0Ticks = 0;
            }

            /// <summary>
            /// 将房间信息转换为 Protobuf 数据包，用于网络传输
            /// </summary>
            public RoomPack ToPack()
            {
                return new RoomPack
                {
                    RoomId = RoomId,
                    RoomName = RoomName ?? "",
                    HostId = Host?.UserId ?? 0,
                    HostName = Host?.UserName ?? "",
                    GuestId = Guest?.UserId ?? -1,
                    GuestName = Guest?.UserName ?? "",
                    Status = Status,
                    HostReady = HostReady,       // ★v2
                    GuestReady = GuestReady,     // ★v2
                    Mode = Mode,                 // ★2026-11-30 房间配置
                    FillAi = FillAI,
                    AllowUndo = AllowUndo
                };
            }

            /// <summary>★v2 重置准备状态（加入者离开时调用）</summary>
            public void ResetReady()
            {
                HostReady = false;
                GuestReady = false;
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  CreateRoom —— 创建房间（★2026-11-30 带房间配置：模式/填充人机/允许悔棋）
        // ════════════════════════════════════════════════════════════════
        public Room CreateRoom(Client host, string roomName, int mode = 0, bool fillAI = false, bool allowUndo = false)
        {
            lock (roomsLock)
            {
                // 如果已在房间中，先离开旧房间
                if (host.CurrentRoom != null)
                {
                    LeaveRoom(host);
                }

                Room room = new Room
                {
                    RoomId = nextRoomId++,
                    RoomName = roomName ?? ("Room " + nextRoomId),
                    Host = host,
                    Guest = null,
                    Status = STATUS_WAITING,
                    HostReady = false,      // ★v2
                    GuestReady = false,     // ★v2
                    Mode = mode,            // ★2026-11-30 房间配置
                    FillAI = fillAI,
                    AllowUndo = allowUndo
                };

                rooms[room.RoomId] = room;
                host.CurrentRoom = room;

                Console.WriteLine($"[RoomManager] 房间创建: ID={room.RoomId}, Name={room.RoomName}, Host={host.UserName}, Mode={(mode == 1 ? "EX" : "经典")}, FillAI={fillAI}");
                return room;
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  JoinRoom —— 加入房间
        // ════════════════════════════════════════════════════════════════
        public (ReturnCode code, Room room) JoinRoom(Client guest, int roomId)
        {
            lock (roomsLock)
            {
                // 如果已在房间中，先离开旧房间
                if (guest.CurrentRoom != null)
                {
                    LeaveRoom(guest);
                }

                if (!rooms.TryGetValue(roomId, out Room room))
                {
                    Console.WriteLine($"[RoomManager] 加入失败: 房间 {roomId} 不存在");
                    return (ReturnCode.NotFound, null);
                }

                // ★2026-12-06：已经开始的对局不允许中途加入。
                //   只看 room.Guest 是否为空不够：填充人机的房间只有房主一人也会开局。
                //   这类房间在列表里不显示，但仍可能通过房间号搜索加入，所以按房间状态判断。
                if (room.Status != STATUS_WAITING)
                {
                    Console.WriteLine($"[RoomManager] 加入失败: 房间 {roomId} 对局已开始，不能中途加入");
                    return (ReturnCode.Full, null);
                }

                if (room.Guest != null)
                {
                    Console.WriteLine($"[RoomManager] 加入失败: 房间 {roomId} 已满");
                    return (ReturnCode.Full, null);
                }

                room.Guest = guest;
                guest.CurrentRoom = room;

                // ★修复问题2: 只重置加入者的准备状态，房主的准备不受影响
                room.GuestReady = false;

                Console.WriteLine($"[RoomManager] 加入成功: Room={roomId}, Guest={guest.UserName}");
                return (ReturnCode.Success, room);
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  LeaveRoom —— 离开房间
        // ════════════════════════════════════════════════════════════════
        public Room LeaveRoom(Client client)
        {
            lock (roomsLock)
            {
                Room room = client.CurrentRoom;
                if (room == null) return null;

                Room affectedRoom = null;

                if (room.Host == client)
                {
                    // 房主离开 → 销毁房间
                    rooms.Remove(room.RoomId);
                    Console.WriteLine($"[RoomManager] 房主 {client.UserName} 离开，房间 {room.RoomId} 销毁");

                    if (room.Guest != null)
                    {
                        room.Guest.CurrentRoom = null;
                        affectedRoom = room; // 通知加入者房间已销毁
                    }
                }
                else if (room.Guest == client)
                {
                    // 加入者离开 → 房间回到等待状态
                    room.Guest = null;
                    room.Status = STATUS_WAITING;
                    room.ResetReady();  // ★v2: 重置准备状态
                    Console.WriteLine($"[RoomManager] 加入者 {client.UserName} 离开房间 {room.RoomId}");
                    affectedRoom = room; // 通知房主
                }

                client.CurrentRoom = null;
                return affectedRoom;
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  DestroyRoom —— ★新增：强制销毁房间（游戏中断线时调用）
        //
        //  无论房主还是加入者断线，只要游戏在 PLAYING 状态，房间直接销毁。
        //  返回被通知的对手 Client（可能为 null）。
        // ════════════════════════════════════════════════════════════════
        public Client DestroyRoom(Client client)
        {
            lock (roomsLock)
            {
                Room room = client.CurrentRoom;
                if (room == null) return null;

                // 找到对手
                Client opponent = (room.Host == client) ? room.Guest : room.Host;

                // 从字典移除
                rooms.Remove(room.RoomId);
                Console.WriteLine($"[RoomManager] 游戏中断线，房间 {room.RoomId} 已销毁");

                // 清理双方引用
                client.CurrentRoom = null;
                if (opponent != null)
                {
                    opponent.CurrentRoom = null;
                }

                return opponent;
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  SetReady —— ★v2 新增：设置玩家准备状态
        //
        //  参数:
        //      client   → 要设置准备的玩家
        //      isReady  → true=准备, false=取消准备
        //  返回:
        //      (返回码, 房间对象)
        //      Success: 设置成功
        //      Fail: 不在任何房间中
        //
        //  逻辑:
        //      1. 找到玩家所在房间
        //      2. 判断是房主还是加入者，设置对应字段
        //      3. 返回房间对象(Controller 负责通知双方)
        // ════════════════════════════════════════════════════════════════
        public (ReturnCode code, Room room) SetReady(Client client, bool isReady)
        {
            lock (roomsLock)
            {
                Room room = client.CurrentRoom;
                if (room == null)
                {
                    Console.WriteLine($"[RoomManager] SetReady 失败: {client.UserName} 不在任何房间中");
                    return (ReturnCode.Fail, null);
                }

                if (room.Host == client)
                {
                    room.HostReady = isReady;
                    Console.WriteLine($"[RoomManager] 房主 {client.UserName} {(isReady ? "准备" : "取消准备")}");
                }
                else if (room.Guest == client)
                {
                    room.GuestReady = isReady;
                    Console.WriteLine($"[RoomManager] 加入者 {client.UserName} {(isReady ? "准备" : "取消准备")}");
                }
                else
                {
                    Console.WriteLine($"[RoomManager] SetReady 失败: {client.UserName} 不在房间 {room.RoomId} 中");
                    return (ReturnCode.Fail, null);
                }

                return (ReturnCode.Success, room);
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  CheckAllReady —— ★v2 新增：检查双方是否都准备
        //
        //  返回:
        //      true = 人数满且双方都准备
        //      false = 人数不满或有人未准备
        // ════════════════════════════════════════════════════════════════
        public bool CheckAllReady(Room room)
        {
            if (room == null) return false;
            if (room.Host == null || room.Guest == null) return false;
            return room.HostReady && room.GuestReady;
        }

        // ════════════════════════════════════════════════════════════════
        //  CheckStartAllowed —— ★2026-11-30 新增：本房间是否允许开始对局
        //
        //  两种情况可开:
        //      1. 双人满且双方都准备（原有规则）
        //      2. 房间勾选了"填充人机"且房主已准备（允许无对手单人与AI开局，
        //         主要用于 EX 联机模式测试；黑方由房主客户端的本地AI执子）
        // ════════════════════════════════════════════════════════════════
        public bool CheckStartAllowed(Room room)
        {
            if (room == null || room.Host == null) return false;
            if (room.Guest == null) return room.FillAI && room.HostReady;   // 填充人机：房主准备即可开局
            return room.HostReady && room.GuestReady;
        }

        // ════════════════════════════════════════════════════════════════
        //  GetRoomList —— 获取所有等待中的房间列表
        // ════════════════════════════════════════════════════════════════
        public List<RoomPack> GetRoomList()
        {
            lock (roomsLock)
            {
                List<RoomPack> list = new List<RoomPack>();
                foreach (var kvp in rooms)
                {
                    Room room = kvp.Value;
                    // 只显示等待中且房主存在的房间（过滤幽灵房间）
                    if (room.Status == STATUS_WAITING && room.Host != null && room.Guest == null)
                    {
                        list.Add(room.ToPack());
                    }
                }
                return list;
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  GetRoom —— 根据房间ID获取房间对象
        // ════════════════════════════════════════════════════════════════
        public Room GetRoom(int roomId)
        {
            lock (roomsLock)
            {
                rooms.TryGetValue(roomId, out Room room);
                return room;
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  GetRoomByClient —— 根据Client引用找到所在房间 ★新增
        // ════════════════════════════════════════════════════════════════
        public Room GetRoomByClient(Client client)
        {
            lock (roomsLock)
            {
                foreach (var kvp in rooms)
                {
                    Room room = kvp.Value;
                    if (room.Host == client || room.Guest == client)
                        return room;
                }
                return null;
            }
        }
    }
}
