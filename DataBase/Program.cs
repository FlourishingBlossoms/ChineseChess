using System.Threading;
using GameServer = Surver.Surver.Surver;

namespace Surver
{
    // 修正：命名空间从 Surver.DataBase 改为 Surver，Program 不应放在 DataBase 命名空间下
    internal class Program
    {
        private static int Main(string[] args)
        {
            try
            {
                GameServer surver = new GameServer(8090);
                Console.WriteLine("服务器启动成功，监听端口8090");

                // ★Linux/systemd 兼容：不能再依赖 Console.ReadLine()。
                //   systemd/nohup 下 stdin 是 /dev/null，ReadLine 会立即返回 null 导致进程退出。
                //   交互式终端按 Ctrl+C 退出；systemd 发 SIGTERM 时走 ProcessExit。
                using (var stop = new ManualResetEventSlim(false))
                {
                    Console.CancelKeyPress += (s, e) =>
                    {
                        e.Cancel = true;
                        stop.Set();
                    };
                    AppDomain.CurrentDomain.ProcessExit += (s, e) => stop.Set();
                    stop.Wait();
                }

                GC.KeepAlive(surver);
                return 0;
            }
            catch (Exception ex)
            {
                // ★Linux 无控制台时 Console.ReadKey() 会抛 InvalidOperationException，直接返回错误码
                Console.WriteLine("服务器启动异常: " + ex.Message);
                return 1;
            }
        }
    }
}
