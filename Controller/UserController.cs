using System;
using SocketGameProtocol;
using Surver.Surver;
using Surver.Room;

using GameServer = Surver.Surver.Surver;

namespace Surver.Controller
{
    // ════════════════════════════════════════════════════════════════
    //  UserController —— 用户请求控制器 (登录/注册)
    //
    //  ★本次改动：Login() 新增踢旧连接逻辑
    //      验证账号密码成功后：
    //        1. 查 server.GetClientByUserName(client.UserName)
    //        2. 如果存在旧连接且不是自己 → 先发 AlreadyLogin 通知 → 再 Close()
    //        3. server.RegisterOnlineUser(client.UserName, client)
    //        4. 返回 Success
    //
    //  被踢的旧连接会收到一个 ReturnCode = AlreadyLogin 的 MainPack，
    //  客户端据此提示"你的账号在其他设备登录"。
    // ════════════════════════════════════════════════════════════════

    internal class UserController : BaseController
    {
        public UserController()
        {
            RequestCode = RequestCode.User;
        }

        // 注册
        public MainPack Logon(GameServer server, MainPack mainPack, Client client)
        {
            if (client.Logon(mainPack) == true)
            {
                mainPack.Returncode = ReturnCode.Success;
                Console.WriteLine("[UserController] 注册成功");
            }
            else
            {
                mainPack.Returncode = ReturnCode.Fail;
                Console.WriteLine("[UserController] 注册失败");
            }
            return mainPack;
        }

        // 登录
        public MainPack Login(GameServer server, MainPack mainPack, Client client)
        {
            // 1. 验证账号密码
            if (client.Login(mainPack) == true)
            {
                // 2. ★新增：踢旧连接
                Client existingClient = server.GetClientByUserName(client.UserName);
                if (existingClient != null && existingClient != client && !existingClient.IsClosed)
                {
                    // ★新增：如果旧连接是软断线（重连场景），转移状态不踢人
                    if (existingClient.IsDisconnected)
                    {
                        // ★2026-12-06：只有"对局进行中"的房间才需要转移给新连接（客户端重连后回到对局）。
                        //   等待中的房间不能转移：重新登录的客户端是从登录界面进入大厅的，
                        //   并不会回到那个房间，转移后房间里只剩一个"不在线"的房主，列表里就成了幽灵房间。
                        //   所以等待中的房间直接按房主离开处理（销毁）。
                        RoomManager.Room staleRoom = existingClient.CurrentRoom;
                        if (staleRoom != null && staleRoom.Status == RoomManager.STATUS_WAITING)
                        {
                            try
                            {
                                RoomController.GetRoomManager()?.LeaveRoom(existingClient);
                                Console.WriteLine($"[UserController] 用户 {client.UserName} 重新登录，原等待中的房间 {staleRoom.RoomId} 已销毁");
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine("[UserController] 重登时清理等待中房间异常: " + ex.Message);
                            }
                        }

                        Console.WriteLine($"[UserController] 用户 {client.UserName} 重连成功，转移房间状态");
                        existingClient.TransferStateTo(client);
                        client.Reconnect();  // 清除断线标记 + 通知对手已重连
                        // 不需要踢旧连接，旧连接的Socket已经断了
                        // 从客户端列表移除旧Client
                        server.RemoveClient(existingClient);

                        // ★修复：对局中重连 → 把当前棋谱发给重连方，客户端据此重建棋盘
                        //   Reason=99 为自定义"棋局重同步"标记（10/11/12 已被再来一局占用）
                        // ★2026-12-06：EX 房间改用 Reason=98 下发"开局时刻+全部 EX 动作"。
                        //   经典走棋记录里没有 EX 的部署动作，按 99 发会让 EX 客户端重建出错。
                        try
                        {
                            RoomManager roomManager = RoomController.GetRoomManager();
                            RoomManager.Room room = roomManager?.GetRoomByClient(client);
                            if (room != null && room.Status == RoomManager.STATUS_PLAYING)
                            {
                                // 取快照与动作定序/记录清空互斥，避免重放时缺动作或串局
                                string exResync = room.Mode == 1 ? room.GetEXResyncString() : null;
                                string moves = room.Mode == 1 ? "" : room.GetMoveListString();
                                MainPack resyncPack = new MainPack
                                {
                                    Requestcode = RequestCode.Game,
                                    Actioncode = ActionCode.GameOver,
                                    Returncode = ReturnCode.Success,
                                    Gameoverpack = new GameOverPack
                                    {
                                        Reason = room.Mode == 1 ? 98 : 99,
                                        Message = room.Mode == 1 ? exResync : moves
                                    }
                                };
                                client.Send(resyncPack);
                                if (room.Mode == 1)
                                    Console.WriteLine($"[UserController] 已向 {client.UserName} 发送 EX 对局恢复（{room.ExSeq} 个动作）");
                                else
                                    Console.WriteLine($"[UserController] 已向 {client.UserName} 发送棋局重同步（{moves.Split(';', StringSplitOptions.RemoveEmptyEntries).Length} 步）");
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("[UserController] 发送棋局重同步异常: " + ex.Message);
                        }
                    }
                    else
                    {
                        // 旧连接还活着 → 踢旧（原有逻辑）
                        Console.WriteLine($"[UserController] 用户 {client.UserName} 重复登录，踢旧连接");

                        // ★2026-12-06：踢人前先处理旧连接所在的"等待中"房间。
                        //   Close() 只在对局进行中才销毁房间；等待中的房间虽然会走 LeaveRoom，
                        //   但如果旧连接此前已被标记关闭，Close() 会直接返回，房间就留在列表里变成幽灵房间
                        //   （表现为：房主被顶号后，房间里仍然显示他创建的房间）。
                        //   对局中的房间不在这里处理，仍由 Close() 通知对手获胜并落库。
                        RoomManager.Room oldRoom = existingClient.CurrentRoom;
                        if (oldRoom != null && oldRoom.Status == RoomManager.STATUS_WAITING)
                        {
                            try
                            {
                                RoomController.GetRoomManager()?.LeaveRoom(existingClient);
                                Console.WriteLine($"[UserController] 被顶号的用户 {existingClient.UserName} 原在等待中的房间 {oldRoom.RoomId}，已按离开房间处理");
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine("[UserController] 顶号时清理等待中房间异常: " + ex.Message);
                            }
                        }

                        MainPack kickNotify = new MainPack
                        {
                            Requestcode = RequestCode.User,
                            Actioncode = ActionCode.Login,
                            Returncode = ReturnCode.AlreadyLogin
                        };
                        existingClient.Send(kickNotify);
                        System.Threading.Thread.Sleep(100);
                        existingClient.Close();
                    }
                }

                // 3. 注册新连接到在线字典
                server.RegisterOnlineUser(client.UserName, client);

                // 4. 返回成功
                mainPack.Returncode = ReturnCode.Success;
                if (mainPack.Loginpack != null)
                {
                    mainPack.Loginpack.UserId = client.UserId;
                }
                Console.WriteLine($"[UserController] 用户 {client.UserName} 登录成功");
            }
            else
            {
                mainPack.Returncode = ReturnCode.Fail;
                Console.WriteLine("[UserController] 登录失败");
            }
            return mainPack;
        }
    }
}
