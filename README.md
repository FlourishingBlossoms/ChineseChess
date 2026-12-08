# 可运行构建（Windows）

`build/` 是这个项目打包好的 Windows 客户端，解压后直接运行，不用装 Unity。

## 运行

1. 下载本分支：GitHub 右上角 **Code → Download ZIP**（或 `git clone -b build`）；
2. 解压后进入 `build/`，双击 `中国象棋.exe`；
3. 单机玩法不需要服务端；联机玩法需要先启动服务端（见
   [server 分支](https://github.com/FlourishingBlossoms/ChineseChess/tree/server)），
   并把 `中国象棋_Data/StreamingAssets/server_ip.txt` 改成服务端所在机器的 IP。

## 说明

- 构建时间：2026-12-06；
- 内容：单机 AI、本地双人、经典联机、EX 实时对战（人机）；
- 这个包**早于答辩前最后几处修复**，EX 双人联机的场景可能还没打进去；
  需要最新效果请用 Unity 打开
  [client 分支](https://github.com/FlourishingBlossoms/ChineseChess/tree/client) 自行 Build；
- 服务端监听 8090 端口，需要 SQL Server，建表语句见 server 分支的 README。
