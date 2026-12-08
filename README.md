# 服务端（.NET 8 Socket 服务器）

联机中国象棋的服务端。TCP 长连接 + Protobuf，负责登录注册、房间管理、走棋转发、对局记录与
EX 模式的动作定序。

## 运行环境

- .NET 8 SDK
- SQL Server（Express 即可），库名 `sockettese`

## 配置数据库

连接串从环境变量 `SURVER_DB_CONN` 读取，代码里没有密码：

```powershell
$env:SURVER_DB_CONN = "Server=localhost\SQLEXPRESS;Database=sockettese;User Id=sa;Password=你的密码;TrustServerCertificate=True;"
```

```bash
export SURVER_DB_CONN="Server=localhost;Database=sockettese;User Id=sa;Password=你的密码;TrustServerCertificate=True;"
```

没有设置这个变量时，会退回本机默认实例 `localhost\SQL8080`，密码位是 `CHANGE_ME`，
需要自行改掉或改用环境变量。

## 建表

首次运行前需要两张表（字段与 `DataBase/UserData.cs` 一致）：

```sql
CREATE TABLE dbo.usertable (
    id       INT IDENTITY(1,1) PRIMARY KEY,
    username NVARCHAR(50)  NOT NULL,
    password NVARCHAR(100) NOT NULL
);

CREATE TABLE dbo.gamerecord (
    id         INT IDENTITY(1,1) PRIMARY KEY,
    host_name  NVARCHAR(50)  NOT NULL,
    guest_name NVARCHAR(50)  NOT NULL,
    winner     INT           NOT NULL,
    end_reason INT           NOT NULL,
    move_list  NVARCHAR(MAX) NULL,
    start_time DATETIME      NOT NULL,
    end_time   DATETIME      NOT NULL
);
```

## 启动

```bash
dotnet run
```

看到 `监听端口8090` 即启动成功，客户端连接本机 8090 端口。

## 结构

| 目录 | 作用 |
| --- | --- |
| `Controller/` | 请求分发：用户、房间、对局 |
| `Room/` | 房间状态、走棋记录、EX 动作日志与重连数据 |
| `DataBase/` | SQL Server 访问（全部参数绑定）与密码哈希 |
| `Surver/` | TCP 监听、连接管理、心跳巡检 |
| `ToolClass/` | 粘包处理与序列化 |
| `SocketGameProtocol.cs` | 由 `SocketGameProtocol.proto` 生成的协议代码 |
