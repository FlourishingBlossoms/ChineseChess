using System;
using SocketGameProtocol;
using Surver.Surver;
using Surver.Room;
using GameServer = Surver.Surver.Surver;

namespace Surver.Controller
{
    // ════════════════════════════════════════════════════════════════
    //  GameController —— 游戏对局控制器 (v1)
    // ════════════════════════════════════════════════════════════════
    //
    //  【职责】
    //      处理游戏对局中的走棋、游戏结束、投降请求。
    //      只做转发，不判规则。规则检测在客户端本地完成。
    //
    //  【方法命名规则】
    //      方法名 = ActionCode 枚举值.ToString()
    //      ActionCode.Move     → Move()
    //      ActionCode.GameOver → GameOver()
    //      ActionCode.Surrender → Surrender()  (预留接口，暂不实现)
    //
    //  【获取 RoomManager 的方式】
    //      RoomManager 不是单例，实例在 RoomController 内部:
    //          RoomController.GetRoomManager()
    //      Room 是 RoomManager 的嵌套类，类型名必须写 RoomManager.Room
    // ════════════════════════════════════════════════════════════════
    internal class GameController : BaseController
    {
        public GameController()
        {
            RequestCode = RequestCode.Game;
        }

        // ════════════════════════════════════════════════════════════════
        //  Move —— 转发走棋给对手
        // ════════════════════════════════════════════════════════════════
        public MainPack Move(GameServer server, MainPack mainPack, Client client)
        {
            if (mainPack.Movepack == null)
            {
                Console.WriteLine("[GameController] Move 失败: MovePack 为空");
                mainPack.Returncode = ReturnCode.Fail;
                return mainPack;
            }

            // 找到玩家所在房间
            RoomManager.Room room = FindRoomByClient(client);
            if (room == null)
            {
                Console.WriteLine($"[GameController] Move 失败: 用户 {client.UserName} 不在任何房间中");
                mainPack.Returncode = ReturnCode.Fail;
                return mainPack;
            }

            if (room.Status != RoomManager.STATUS_PLAYING)
            {
                Console.WriteLine($"[GameController] Move 失败: 房间 {room.RoomId} 不在游戏中");
                mainPack.Returncode = ReturnCode.Fail;
                return mainPack;
            }

            // ★2026-12-05：悔棋记为单独一步（ChessId = -2）。只写入对局记录，不转发给对手。
            //   悔棋只在"填充人机"的房间里发生（对手是本机AI），没有真人对手需要同步棋盘。
            if (mainPack.Movepack.ChessId == RoomManager.UNDO_MOVE_ID)
            {
                // 房间未开启"允许悔棋"时不记录，直接忽略这次请求
                if (!room.AllowUndo)
                {
                    Console.WriteLine($"[GameController] 忽略悔棋: 房间 {room.RoomId} 未开启允许悔棋");
                    return null;
                }
                room.AddMove(mainPack.Movepack);
                Console.WriteLine($"[GameController] 记录悔棋: {client.UserName} (房间 {room.RoomId})");
                return null;
            }

            // 构造转发包，发给对手
            MainPack forwardPack = new MainPack
            {
                Requestcode = RequestCode.Game,
                Actioncode = ActionCode.Move,
                Returncode = ReturnCode.Success,
                Movepack = mainPack.Movepack
            };

            Client opponent = (room.Host == client) ? room.Guest : room.Host;
            if (opponent != null)
            {
                opponent.Send(forwardPack);
                Console.WriteLine($"[GameController] 转发走棋: {client.UserName} → {opponent.UserName} " +
                    $"棋子{mainPack.Movepack.ChessId} ({mainPack.Movepack.FromX},{mainPack.Movepack.FromY})→({mainPack.Movepack.ToX},{mainPack.Movepack.ToY})");
            }

            // ★新增：记录走棋到房间（用于对局记录）
            room.AddMove(mainPack.Movepack);

            // 不需要返回包给发送者（发送者本地已执行了移动）
            return null;
        }

        // ════════════════════════════════════════════════════════════════
        //  GameOver —— 转发游戏结束给对手，重置房间状态
        // ════════════════════════════════════════════════════════════════
        public MainPack GameOver(GameServer server, MainPack mainPack, Client client)
        {
            if (mainPack.Gameoverpack == null)
            {
                Console.WriteLine("[GameController] GameOver 失败: GameOverPack 为空");
                mainPack.Returncode = ReturnCode.Fail;
                return mainPack;
            }

            RoomManager.Room room = FindRoomByClient(client);
            if (room == null)
            {
                Console.WriteLine($"[GameController] GameOver 失败: 用户 {client.UserName} 不在任何房间中");
                mainPack.Returncode = ReturnCode.Fail;
                return mainPack;
            }

            // 转发给对手
            MainPack forwardPack = new MainPack
            {
                Requestcode = RequestCode.Game,
                Actioncode = ActionCode.GameOver,
                Returncode = ReturnCode.Success,
                Gameoverpack = mainPack.Gameoverpack
            };

            Client opponent = (room.Host == client) ? room.Guest : room.Host;
            if (opponent != null)
            {
                opponent.Send(forwardPack);
                Console.WriteLine($"[GameController] 转发游戏结束: {client.UserName} → {opponent.UserName} " +
                    $"winner={mainPack.Gameoverpack.Winner} reason={mainPack.Gameoverpack.Reason}");
            }

            // ★修复：防止重复保存记录（双方都可能发GameOver，只存第一次）
            //   原实现是普通 bool 的"先检查再置位"，两个 socket 回调线程可同时通过检查，
            //   导致同一局 INSERT 两次（DB 中 id=3/4、5/6 就是这样产生的）。
            //   这里用 room.RecordLock 把"检查+占位"做成原子操作。
            bool shouldSave = false;
            lock (room.RecordLock)
            {
                if (!room.RecordSaved)
                {
                    room.RecordSaved = true;   // 先占位，阻止另一线程进入
                    shouldSave = true;
                }
            }

            if (shouldSave)
            {
                try
                {
                    bool saved = client.getuserdata?.SaveGameRecord(
                        room.Host?.UserName ?? "",
                        room.Guest?.UserName ?? "",
                        mainPack.Gameoverpack.Winner,
                        mainPack.Gameoverpack.Reason,
                        room.GetMoveListString(),
                        room.StartTime
                    ) ?? false;

                    if (!saved)
                    {
                        // 保存失败则释放占位，允许后续 GameOver / 结算路径重试
                        lock (room.RecordLock) room.RecordSaved = false;
                        Console.WriteLine("[GameController] 保存对局记录失败（返回 false），已释放占位");
                    }
                }
                catch (Exception ex)
                {
                    lock (room.RecordLock) room.RecordSaved = false;
                    Console.WriteLine("[GameController] 保存对局记录异常: " + ex.Message);
                }
            }
            else
            {
                Console.WriteLine($"[GameController] 房间 {room.RoomId} 记录已保存，跳过重复保存");
            }

            // 重置房间状态：游戏中 → 等待中
            room.Status = RoomManager.STATUS_WAITING;
            room.HostReady = false;
            room.GuestReady = false;
            Console.WriteLine($"[GameController] 房间 {room.RoomId} 状态重置为等待中");

            return null;
        }

        // ════════════════════════════════════════════════════════════════
        //  Surrender —— 再来一局（Rematch）
        //
        //  复用预留的 Surrender ActionCode 实现再来一局功能。
        //  GameOverPack.Reason 约定：
        //    10 = 再来一局请求（A→B）
        //    11 = 再来一局接受（B→A），服务端重置房间并发 StartGame 给双方
        //    12 = 再来一局拒绝（B→A）
        // ════════════════════════════════════════════════════════════════
        public MainPack Surrender(GameServer server, MainPack mainPack, Client client)
        {
            if (mainPack.Gameoverpack == null)
            {
                Console.WriteLine("[GameController] Surrender: GameOverPack 为空");
                mainPack.Returncode = ReturnCode.Fail;
                return mainPack;
            }

            int reason = mainPack.Gameoverpack.Reason;
            RoomManager.Room room = FindRoomByClient(client);
            if (room == null)
            {
                Console.WriteLine($"[GameController] Surrender: 用户 {client.UserName} 不在房间中");
                mainPack.Returncode = ReturnCode.Fail;
                mainPack.Gameoverpack.Message = "不在房间中";
                return mainPack;
            }

            Client opponent = (room.Host == client) ? room.Guest : room.Host;

            // ===== Reason 10: 再来一局请求 → 转发给对手 =====
            if (reason == 10)
            {
                // ★2026-12-06：填充人机的房间没有真人对手，请求即视为双方同意，直接重开
                if (opponent == null || opponent.IsClosed || opponent.IsDisconnected)
                {
                    if (room.FillAI && room.Guest == null)
                    {
                        RestartForRematch(room, client, null);
                        return null;
                    }
                    mainPack.Returncode = ReturnCode.Fail;
                    mainPack.Gameoverpack.Message = "对手已离开";
                    Console.WriteLine($"[GameController] 再来一局请求: {client.UserName} 的对手已离开");
                    return mainPack;
                }

                MainPack forward = new MainPack
                {
                    Requestcode = RequestCode.Game,
                    Actioncode = ActionCode.Surrender,
                    Returncode = ReturnCode.Success,
                    Gameoverpack = new GameOverPack
                    {
                        Winner = 0,
                        Reason = 10,
                        Message = client.UserName
                    }
                };
                opponent.Send(forward);
                Console.WriteLine($"[GameController] 再来一局请求: {client.UserName} → {opponent.UserName}");
                return null;
            }

            // ===== Reason 11: 再来一局接受 → 重置房间 + 通知双方重载场景 =====
            if (reason == 11)
            {
                if (opponent == null || opponent.IsClosed)
                {
                    mainPack.Returncode = ReturnCode.Fail;
                    mainPack.Gameoverpack.Message = "对手已离开";
                    return mainPack;  // 返回失败给接受者
                }

                // 重置房间状态为游戏中
                room.Status = RoomManager.STATUS_PLAYING;
                room.HostReady = true;
                room.GuestReady = true;
                room.ResetRecord();  // ★新增：重置对局记录，开始新一局

                RestartForRematch(room, client, opponent);
                Console.WriteLine($"[GameController] 再来一局接受: 房间 {room.RoomId} 重新开始游戏");
                return null;  // 双方都已收到通知，不需要额外返回
            }

            // ===== Reason 12: 再来一局拒绝 → 转发给邀请者 =====
            if (reason == 12)
            {
                if (opponent == null || opponent.IsClosed)
                    return null;

                MainPack forward = new MainPack
                {
                    Requestcode = RequestCode.Game,
                    Actioncode = ActionCode.Surrender,
                    Returncode = ReturnCode.Success,
                    Gameoverpack = new GameOverPack
                    {
                        Winner = 0,
                        Reason = 12,
                        Message = "对手拒绝了再来一局"
                    }
                };
                opponent.Send(forward);
                Console.WriteLine($"[GameController] 再来一局拒绝: {client.UserName} → {opponent.UserName}");
                return null;
            }

            Console.WriteLine($"[GameController] Surrender: 未知 Reason={reason}");
            mainPack.Returncode = ReturnCode.Fail;
            return mainPack;
        }

        // ════════════════════════════════════════════════════════════════
        //  RestartForRematch —— 再来一局：通知相关玩家重载对局场景
        //  调用前房间已重置为"游戏中"。opponent 可为 null（填充人机、无真人对手的房间）。
        // ════════════════════════════════════════════════════════════════
        private static void RestartForRematch(RoomManager.Room room, Client requester, Client opponent)
        {
            MainPack acceptNotify = new MainPack
            {
                Requestcode = RequestCode.Game,
                Actioncode = ActionCode.Surrender,
                Returncode = ReturnCode.Success,
                Gameoverpack = new GameOverPack
                {
                    Winner = 0,
                    Reason = 11,
                    Message = "对手接受了再来一局"
                }
            };
            if (opponent != null) opponent.Send(acceptNotify);
            requester.Send(acceptNotify);   // 双方收到后各自重载对局场景（EX 会重新对表）
        }

        // ════════════════════════════════════════════════════════════════
        //  NotifyDisconnect —— 玩家断线时通知对手（供 Client.Close() 调用）
        // ════════════════════════════════════════════════════════════════
        public static void NotifyDisconnect(Client client)
        {
            try
            {
                // ★修复：RoomManager 不是单例，通过 RoomController.GetRoomManager() 获取
                RoomManager roomManager = RoomController.GetRoomManager();
                if (roomManager == null) return;

                RoomManager.Room room = roomManager.GetRoomByClient(client);
                if (room == null) return;
                if (room.Status != RoomManager.STATUS_PLAYING) return;

                Client opponent = (room.Host == client) ? room.Guest : room.Host;
                if (opponent == null) return;

                // 判断断线者的颜色：房主=红方(1)，加入者=黑方(2)
                int winnerColor = (room.Host == client) ? 2 : 1;

                MainPack notify = new MainPack
                {
                    Requestcode = RequestCode.Game,
                    Actioncode = ActionCode.GameOver,
                    Returncode = ReturnCode.Success,
                    Gameoverpack = new GameOverPack
                    {
                        Winner = winnerColor,
                        Reason = 3,  // 3=对方断线
                        Message = $"对手 {client.UserName} 断线，你赢了！"
                    }
                };

                opponent.Send(notify);
                Console.WriteLine($"[GameController] 通知 {opponent.UserName}: 对手 {client.UserName} 断线");

                // 重置房间状态
                room.Status = RoomManager.STATUS_WAITING;
                room.HostReady = false;
                room.GuestReady = false;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[GameController] NotifyDisconnect 异常: " + ex.Message);
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  ★新增：QueryRoom —— 查询对局记录
        //  复用 ActionCode.QueryRoom + RequestCode.Game → 路由到此处
        //
        //  GameOverPack.Reason 约定：
        //    0  = 查询对局列表（返回当前用户最近50条）
        //    >0 = 查询指定ID的走棋详情（用于回放）
        //
        //  返回数据放在 GameOverPack.Message 里：
        //    列表: "id|host|guest|winner|reason|date;id|host|guest|winner|reason|date;..."
        //    详情: "host|guest|winner|reason|f3,4t5,4;f5,2t4,3;..."
        // ════════════════════════════════════════════════════════════════
        public MainPack QueryRoom(GameServer server, MainPack mainPack, Client client)
        {
            if (mainPack.Gameoverpack == null)
                mainPack.Gameoverpack = new GameOverPack();

            int reason = mainPack.Gameoverpack.Reason;

            if (reason == 0)
            {
                // 查询对局列表
                string records = client.getuserdata?.QueryGameRecords(client.UserName) ?? "";
                mainPack.Gameoverpack.Message = records;
                Console.WriteLine($"[GameController] 查询 {client.UserName} 的对局记录列表");
            }
            else
            {
                // 查询指定ID的走棋详情
                string detail = client.getuserdata?.QueryGameRecordDetail(reason) ?? "";
                mainPack.Gameoverpack.Message = detail;
                Console.WriteLine($"[GameController] 查询对局 {reason} 的走棋详情");
            }

            mainPack.Returncode = ReturnCode.Success;
            return mainPack;
        }

        // ════════════════════════════════════════════════════════════════
        //  ★2026-11-30 EX 联机（方案A：动作转发 + 统一时钟，服务端不懂规则）
        //
        //  方法名与生成的 ActionCode 枚举成员一致：Exbegin / Exsync / Exaction / Exend
        //  （protoc 对 "EXBegin" 生成 C# 名为 "Exbegin"，反射按 ToString() 匹配）
        // ════════════════════════════════════════════════════════════════

        // ── Exsync：SNTP式时间探测回声 ──
        //  客户端发 {client_send_ticks=t0}；服务端填 server_recv_ticks=t1 原样回传。
        //  客户端取 3 次探测中 RTT 最小者算时钟偏移。
        public MainPack Exsync(GameServer server, MainPack mainPack, Client client)
        {
            if (mainPack.Exsyncpack == null)
                mainPack.Exsyncpack = new EXSyncPack();

            mainPack.Exsyncpack.ServerRecvTicks = DateTime.Now.Ticks;
            mainPack.Returncode = ReturnCode.Success;
            return mainPack;   // 回给发送者
        }

        // ── Exbegin：EX 开局对表 ──
        //  客户端加载完 EX 场景后发起；服务端对本房间**只定一次 T0**（now+3s），
        //  先到者触发、后到者复用同一 T0，并向房间内所有人广播 EXBegin。
        public MainPack Exbegin(GameServer server, MainPack mainPack, Client client)
        {
            RoomManager.Room room = FindRoomByClient(client);
            if (room == null)
            {
                Console.WriteLine("[GameController] Exbegin 失败: 不在任何房间中");
                mainPack.Returncode = ReturnCode.Fail;
                return mainPack;
            }

            lock (room.RecordLock)
            {
                if (!room.T0Set)
                {
                    room.T0Ticks = DateTime.Now.Ticks + TimeSpan.FromSeconds(3).Ticks;   // 3秒倒计时开局
                    room.T0Set = true;
                    Console.WriteLine($"[GameController] 房间 {room.RoomId} EX 开局对表完成: T0 已确定");
                }
            }

            MainPack begin = new MainPack
            {
                Requestcode = RequestCode.Game,
                Actioncode = ActionCode.Exbegin,
                Returncode = ReturnCode.Success,
                Exbeginpack = new EXBeginPack
                {
                    ServerTicks = DateTime.Now.Ticks,
                    StartTicks = room.T0Ticks
                }
            };

            if (room.Host != null) room.Host.Send(begin);
            if (room.Guest != null) room.Guest.Send(begin);
            Console.WriteLine($"[GameController] EXBegin 广播: 房间 {room.RoomId}, T0={room.T0Ticks}");
            return null;   // 已广播给双方（含发起者），无需再回包
        }

        // ── Exaction：EX 实时动作定序广播（含发起者自己）──
        //  服务端不理解动作含义：打序号 → 广播双方 → 记动作日志（棋谱）。
        public MainPack Exaction(GameServer server, MainPack mainPack, Client client)
        {
            if (mainPack.Exactionpack == null)
            {
                Console.WriteLine("[GameController] Exaction 失败: EXActionPack 为空");
                mainPack.Returncode = ReturnCode.Fail;
                return mainPack;
            }

            RoomManager.Room room = FindRoomByClient(client);
            if (room == null || room.Status != RoomManager.STATUS_PLAYING)
            {
                mainPack.Returncode = ReturnCode.Fail;
                return mainPack;
            }

            // 定序：服务端收到顺序即世界顺序。序号、落库记录、恢复用的发生时刻在同一把锁内写入，
            //   重连方取快照时拿到的记录一定是连续、完整的。
            int seq;
            lock (room.RecordLock)
            {
                seq = ++room.ExSeq;
                mainPack.Exactionpack.Seq = seq;
                room.AddEXAction(mainPack.Exactionpack);
                room.AddEXResyncAction(mainPack.Exactionpack, room.EXElapsedSeconds());
            }

            MainPack broadcast = new MainPack
            {
                Requestcode = RequestCode.Game,
                Actioncode = ActionCode.Exaction,
                Returncode = ReturnCode.Success,
                Exactionpack = mainPack.Exactionpack
            };

            if (room.Host != null) room.Host.Send(broadcast);
            if (room.Guest != null) room.Guest.Send(broadcast);

            Console.WriteLine($"[GameController] EX动作#{seq}: {client.UserName} type={mainPack.Exactionpack.Type} " +
                $"from={mainPack.Exactionpack.FromId} ({mainPack.Exactionpack.Tx},{mainPack.Exactionpack.Ty}) card={mainPack.Exactionpack.Card}");
            return null;
        }

        // ── Exend：EX 对局结束（先到先判）──
        //  客户端本地检测吃将/材料结算后上报；服务端广播双方（含上报者，
        //  上报者本地结算界面由死亡检查自行弹出），落库一局一次，房间回到等待。
        public MainPack Exend(GameServer server, MainPack mainPack, Client client)
        {
            if (mainPack.Expendpack == null)
            {
                Console.WriteLine("[GameController] Exend 失败: EXEndPack 为空");
                mainPack.Returncode = ReturnCode.Fail;
                return mainPack;
            }

            RoomManager.Room room = FindRoomByClient(client);
            if (room == null)
            {
                Console.WriteLine($"[GameController] Exend 失败: 用户 {client.UserName} 不在任何房间中");
                mainPack.Returncode = ReturnCode.Fail;
                return mainPack;
            }

            FinishEXGame(room, client, mainPack.Expendpack.Winner, mainPack.Expendpack.Reason);
            return null;
        }

        // ── EndEXGame：对局未正常结束（主动退出 / 掉线超时）时由服务端直接判定 ──
        //  由 RoomController.LeaveRoom 和 Client.Close 调用：对手获胜、双方都收到 EXEnd、落库。
        //  退出/掉线的一方随后就会离开房间，这条通知只是让它的客户端及时收起对局。
        public static void EndEXGame(GameServer server, RoomManager.Room room, Client leaver, int winner, string message)
        {
            if (room == null) return;
            Console.WriteLine($"[GameController] EX 对局由服务端结束: 房间 {room.RoomId} winner={winner}（{message}）");
            new GameController().FinishEXGame(room, leaver, winner, 3);
        }

        /// <summary>
        /// EX 对局收尾（广播结束 → 落库 → 房间回到等待）。
        /// reason：0=吃将 1=对方掉线超时 2=材料结算 3=对方退出对局
        /// </summary>
        private void FinishEXGame(RoomManager.Room room, Client reporter, int winner, int reason)
        {
            MainPack broadcast = new MainPack
            {
                Requestcode = RequestCode.Game,
                Actioncode = ActionCode.Exend,
                Returncode = ReturnCode.Success,
                Expendpack = new EXEndPack
                {
                    Winner = winner,
                    Reason = reason
                }
            };
            if (room.Host != null) room.Host.Send(broadcast);
            if (room.Guest != null) room.Guest.Send(broadcast);
            Console.WriteLine($"[GameController] EX结束广播: 房间 {room.RoomId} winner={winner} reason={reason}");

            // 落库（一局一次，EX动作日志作为棋谱）
            bool shouldSave = false;
            lock (room.RecordLock)
            {
                if (!room.ExRecordSaved)
                {
                    room.ExRecordSaved = true;
                    shouldSave = true;
                }
            }
            if (shouldSave)
            {
                try
                {
                    bool saved = reporter?.getuserdata?.SaveGameRecord(
                        room.Host?.UserName ?? "",
                        room.Guest?.UserName ?? "",
                        winner,
                        reason,
                        room.GetEXLogString(),
                        room.StartTime
                    ) ?? false;
                    if (!saved)
                    {
                        lock (room.RecordLock) room.ExRecordSaved = false;
                        Console.WriteLine("[GameController] EX 对局记录保存失败（返回 false），已释放占位");
                    }
                }
                catch (Exception ex)
                {
                    lock (room.RecordLock) room.ExRecordSaved = false;
                    Console.WriteLine("[GameController] EX 对局记录保存异常: " + ex.Message);
                }
            }

            // 房间回到等待
            room.Status = RoomManager.STATUS_WAITING;
            room.HostReady = false;
            room.GuestReady = false;
        }

        // ════════════════════════════════════════════════════════════════
        //  辅助：通过 Client 找到所在房间
        // ════════════════════════════════════════════════════════════════
        private RoomManager.Room FindRoomByClient(Client client)
        {
            // ★修复：RoomManager 不是单例，通过 RoomController.GetRoomManager() 获取
            return RoomController.GetRoomManager()?.GetRoomByClient(client);
        }
    }
}
