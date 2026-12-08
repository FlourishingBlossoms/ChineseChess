# 中国象棋（联机对战）

大创项目：Unity 客户端 + .NET 8 Socket 服务端的联机中国象棋平台。

四种玩法：单机 AI、本地双人、经典联机（回合制）、EX 资源实时对战（自研玩法）。
四档 AI 统一接入 DeepSeek 的思考模式，模型不可用时回退本地搜索引擎。

## 分支结构

| 分支 | 内容 | 说明 |
| --- | --- | --- |
| [`client`](https://github.com/FlourishingBlossoms/ChineseChess/tree/client) | Unity 客户端 | 象棋客户端，含网络模块、UI 与资源（大文件使用 Git LFS） |
| [`server`](https://github.com/FlourishingBlossoms/ChineseChess/tree/server) | C# 服务端 | Socket 服务器，Protobuf 协议，含房间、数据库等模块 |
| [`build`](https://github.com/FlourishingBlossoms/ChineseChess/tree/build) | Windows 构建 | 打包好的客户端，解压即可运行，不用装 Unity |

## 获取代码

```bash
# 客户端（Unity 项目，用 Unity Hub 打开，版本 2022.3.43f1c1）
git clone -b client https://github.com/FlourishingBlossoms/ChineseChess.git

# 服务端（用 Visual Studio 打开 Surver.sln，或 dotnet run）
git clone -b server https://github.com/FlourishingBlossoms/ChineseChess.git
```

> 客户端分支包含 LFS 大文件，克隆前请先安装并初始化 [Git LFS](https://git-lfs.com/)（`git lfs install`）。

## 只想试玩？

不用装 Unity：到 [`build`](https://github.com/FlourishingBlossoms/ChineseChess/tree/build) 分支
点 **Code → Download ZIP**，解压后双击 `build/中国象棋.exe`。单机玩法不需要服务端。

服务端的数据库配置、建表语句和启动方式见 server 分支的 `README.md`。

## 客户端目录

| 路径 | 作用 |
| --- | --- |
| `Assets/做出来的东西/Manager 脚本/` | 棋盘、棋子、走子规则、悔棋 |
| `Assets/做出来的东西/AI/` | 四档 AI：LLM 选步 + 本地搜索兜底 |
| `Assets/做出来的东西/EX模式/` | EX 实时玩法：配置、控制器、走法生成、实时 AI |
| `Assets/做出来的东西/联机房间/` | 房间列表、房间配置、等待界面 |
| `Assets/做出来的东西/多人模式/` | 网络请求（走棋、结算、记录、EX 动作） |
| `Assets/做出来的东西/UI标识/` | 登录、开始界面、对局界面、回放 |
| `Docs/SocketGameProtocol.proto` | 双端共用的协议定义 |

---

# 如何自己做一个新模式

以现有的「经典联机」和「EX 实时对战」为参照，新增一个玩法大致是六步。建议先读
`Docs/EX模式联机_设计讲解.md`，那份文档把 EX 从规则到同步讲了一遍。

## 第 0 步：先决定同步模型

这一步决定后面所有工作量：

| 玩法特征 | 同步方式 | 参考实现 |
| --- | --- | --- |
| 同一时刻只有一方能行动（棋类、卡牌） | 服务端转发动作，对方执行 | 经典联机：`GameController.Move` |
| 双方可以同时行动（实时对战） | 事件同步：两端各自模拟，服务端只定序广播 | EX：`GameController.Exaction` |

事件同步的好处是服务端不需要理解规则，带宽只跟动作数量有关；代价是客户端必须能把同一串动作
推导出同一个状态，所以随机数和时间必须由服务端给定，或者两端可复现。

## 第 1 步：扩展协议

1. 在 `Docs/SocketGameProtocol.proto` 的 `ActionCode` 里加动作码；
2. 在 `MainPack` 里加消息字段；
3. 用 protoc 重新生成 `SocketGameProtocol.cs`，客户端和服务端各替换一份（两端必须同版本）。

EX 就是这么加的：`EXBegin / EXSync / EXAction / EXEnd` 四个动作，对应四个消息包。

## 第 2 步：服务端加处理函数

服务端是**按方法名反射路由**的：`MainPack.Actioncode` 的枚举名，直接对应
`Controller/GameController.cs` 里的方法名。

```csharp
// 方法名必须与 ActionCode 枚举成员完全一致
public MainPack YourAction(GameServer server, MainPack mainPack, Client client)
{
    // ……处理
    return null;          // 返回 null 表示自己已经 Send 过；返回 MainPack 则自动回给发起者
}
```

新增玩法通常还要动这几处：

- **房间模式**：`RoomPack.Mode` 现在 0 = 经典、1 = EX，新模式用 2；
- **房间状态**：需要跨动作保存的数据（计时起点、动作序号、日志）放到 `RoomManager.Room` 里，
  EX 的 `T0Ticks / ExSeq / exActionList` 就是范例；
- **广播**：`room.Host.Send(pack)` / `room.Guest.Send(pack)`，注意发起者自己也要收到；
- **定序与落库**：EX 在 `RecordLock` 里同时写「序号、棋谱、重连时间表」三份，保证重连方拿到的
  记录是连续的。

## 第 3 步：客户端加模式入口、场景和控制器

1. **入口**：开始界面（`UI标识/开始界面UI.cs`）与房间配置（`联机房间/RoomUIControl.cs`）里加模式选项，
   把模式值写进 `RoomPack.Mode`；
2. **选场景**：`联机房间/RoomWaitUIControl.cs` 按 `Mode` 决定加载哪个场景
   （EX 是 `EX联机游戏界面`，不在 Build Settings 时退回单机的 `EX模式游戏界面`）；
3. **场景**要加进 Build Settings，`SceneLoader` 是按场景名加载的；
4. **控制器**：照 `EX模式/RTGameController.cs` 的骨架写，关键是三件事
   - 收到动作：按 `Seq` 顺序执行，乱序先缓存，缺号就等；执行前做本地校验（资源够不够、冷却好没好）；
   - 断线重连：`ResyncFromNetwork` 按「T0 + 已过秒数 + 动作」重放，把资源和冷却算回当前时刻；
   - 执行入口：玩家和 AI 走同一个入口，保证规则只写一遍。

## 第 4 步：复用现成的东西

这些不用重写，注册一下请求就能用：

- 登录注册、房间列表、创建/加入、准备/开始 —— `多人模式/` 下的 Request 类；
- 心跳、断线重连、同账号踢下线 —— `ClientManager` 与 `GameFace`；
- 对局记录与回放 —— 服务端结算时落库，客户端用 `GameRecordRequest` 查询。

## 第 5 步：数值集中放

把军饷、冷却、阶段时间这类可调数值放进一个 static 配置类（参考 `EX模式/RTConfig.cs`），
调平衡只改这一个文件，不要散落在逻辑里。

## 第 6 步：自测清单

- [ ] 双开客户端，创建房间、加入、准备、开局
- [ ] 双方同时操作，两端画面一致（事件同步模式重点看这个）
- [ ] 强制断网 30 秒内重连，棋盘与资源是否恢复到当前时刻
- [ ] 一方退出或掉线超时，结算是否正确
- [ ] 再来一局后，序号、计时、资源是否重置
- [ ] 新模式场景加入 Build Settings，打包后能正常加载

## 约定

- **服务端不校验动作是否合法**。这是为了让服务端轻量、对延迟不敏感而做的取舍；
  需要防作弊时应改为服务端权威模拟。
- **密码和密钥不提交**：数据库连接串走 `SURVER_DB_CONN` 环境变量，
  LLM 的 Key 走 `StreamingAssets/llm_config.json`（已 gitignore）或 `DEEPSEEK_API_KEY`。
- 大文件（png / prefab / unity / asset）走 Git LFS。

## 文档

- `Docs/EX模式联机_设计讲解.md`：EX 玩法的规则、同步与实现
- `Docs/SocketGameProtocol.proto`：协议定义
- server 分支的 `README.md`：数据库配置与启动
