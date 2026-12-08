using System;
using System.Linq;
using System.Security.Cryptography;
using SocketGameProtocol;
using Google.Protobuf;
using Microsoft.Data.SqlClient;

namespace Surver.DataBase
{
    internal class UserData : IDisposable
    {
        private SqlConnection sqlConnection;
        private bool disposed = false;

        // ★ 数据库连接：默认本机 SQL Server 实例 SQL8080 / 库 sockettese。
        //   换机器或换实例时不必改代码 —— 设置环境变量 SURVER_DB_CONN 覆盖即可。例如（PowerShell）：
        //   $env:SURVER_DB_CONN = "Server=localhost\SQLEXPRESS;Database=sockettese;User Id=sa;Password=你的密码;TrustServerCertificate=True;"
        //   注意：不要把真实密码写进代码或提交到仓库。
        private static readonly string con = Environment.GetEnvironmentVariable("SURVER_DB_CONN")
            ?? "Server=localhost\\SQL8080;Database=sockettese;User Id=sa;Password=CHANGE_ME;TrustServerCertificate=True;";

        public UserData()
        {
            try
            {
                sqlConnection = new SqlConnection(con);
                sqlConnection.Open();
                Console.WriteLine("[DB] SQL Server 数据库连接成功: " + sqlConnection.DataSource + " / " + sqlConnection.Database);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[DB] SQL Server 数据库连接失败: " + ex.Message);
                // ★安全：不要把含密码的连接串打印到控制台/日志
                try
                {
                    var csb = new SqlConnectionStringBuilder(con);
                    Console.WriteLine($"[DB] 目标实例: {csb.DataSource} / 数据库: {csb.InitialCatalog} / 账号: {csb.UserID}");
                }
                catch { }
                Console.WriteLine("[DB] 请检查:");
                Console.WriteLine("  1. SQL Server 服务是否已启动");
                Console.WriteLine("  2. 实例名是否正确（默认 localhost\\SQL8080，可用环境变量 SURVER_DB_CONN 覆盖）");
                Console.WriteLine("  3. 账号密码是否正确");
                Console.WriteLine("  4. 是否允许 TCP/IP 连接（SQL Server 配置管理器 → 网络配置 → 协议）");

                try { sqlConnection?.Dispose(); } catch { }
                sqlConnection = null;
            }
        }

        public bool Logon(MainPack pack)
        {
            if (pack == null || pack.Loginpack == null)
            {
                Console.WriteLine("[DB] 注册失败: pack 或 Loginpack 为空");
                return false;
            }

            string username = pack.Loginpack.Username;
            string password = pack.Loginpack.Password;

            // ★安全修复：服务端校验用户名/密码，避免超长用户名写库失败或空账号
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            {
                Console.WriteLine("[DB] 注册失败: 用户名或密码为空");
                return false;
            }
            if (username.Length > 50)
            {
                Console.WriteLine("[DB] 注册失败: 用户名超过 50 字符");
                return false;
            }

            Console.WriteLine($"[DB] 开始注册: username={username}");

            try
            {
                if (sqlConnection == null)
                {
                    Console.WriteLine("[DB] 数据库连接未初始化，尝试重新连接...");
                    sqlConnection = new SqlConnection(con);
                }

                if (sqlConnection.State != System.Data.ConnectionState.Open)
                {
                    Console.WriteLine("[DB] 连接未打开，尝试打开...");
                    sqlConnection.Open();
                    Console.WriteLine("[DB] 连接打开成功");
                }

                string checkUserSql = "SELECT COUNT(*) FROM dbo.usertable WHERE username = @username";
                using (SqlCommand cmd = new SqlCommand(checkUserSql, sqlConnection))
                {
                    cmd.Parameters.AddWithValue("@username", username);
                    int count = Convert.ToInt32(cmd.ExecuteScalar());
                    Console.WriteLine($"[DB] 查询到 {count} 条同名记录");
                    if (count > 0)
                    {
                        Console.WriteLine($"[DB] 用户名 {username} 已被注册");
                        return false;
                    }
                }

                string insertSql = "INSERT INTO dbo.usertable (username, password) VALUES (@username, @password)";
                using (SqlCommand cmd = new SqlCommand(insertSql, sqlConnection))
                {
                    cmd.Parameters.AddWithValue("@username", username);
                    // ★安全修复：密码加盐哈希后入库（PBKDF2-SHA256），不再存明文
                    cmd.Parameters.AddWithValue("@password", HashPassword(password));
                    int result = cmd.ExecuteNonQuery();
                    Console.WriteLine($"[DB] INSERT 影响 {result} 行");
                    return result > 0;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[DB] 注册异常: " + ex.GetType().Name + " — " + ex.Message);
                Console.WriteLine("[DB] 堆栈: " + ex.StackTrace?.Substring(0, Math.Min(300, ex.StackTrace.Length)));
                return false;
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  ★新增：Login —— 登录验证
        //  逻辑: SELECT COUNT(*) 匹配用户名+密码
        //  返回: true=登录成功, false=登录失败
        // ════════════════════════════════════════════════════════════════
        public bool Login(MainPack pack)
        {
            if (pack == null || pack.Loginpack == null)
            {
                Console.WriteLine("[DB] 登录失败: pack 或 Loginpack 为空");
                return false;
            }

            string username = pack.Loginpack.Username;
            string password = pack.Loginpack.Password;

            Console.WriteLine($"[DB] 开始登录: username={username}");

            try
            {
                if (sqlConnection == null)
                {
                    Console.WriteLine("[DB] 数据库连接未初始化，尝试重新连接...");
                    sqlConnection = new SqlConnection(con);
                }

                if (sqlConnection.State != System.Data.ConnectionState.Open)
                {
                    Console.WriteLine("[DB] 连接未打开，尝试打开...");
                    sqlConnection.Open();
                    Console.WriteLine("[DB] 连接打开成功");
                }

                // 查询该用户名的密码（哈希），在内存中校验
                string loginSql = "SELECT TOP 1 password FROM dbo.usertable WHERE username = @username";
                using (SqlCommand cmd = new SqlCommand(loginSql, sqlConnection))
                {
                    cmd.Parameters.AddWithValue("@username", username);
                    object result = cmd.ExecuteScalar();

                    if (result == null || result == DBNull.Value)
                    {
                        Console.WriteLine($"[DB] 用户 {username} 登录失败: 账号不存在");
                        return false;
                    }

                    string stored = Convert.ToString(result) ?? "";
                    if (!VerifyPassword(password, stored))
                    {
                        Console.WriteLine($"[DB] 用户 {username} 登录失败: 密码错误");
                        return false;
                    }

                    // ★兼容历史明文密码：首次成功登录后自动升级为 PBKDF2 哈希
                    if (!stored.StartsWith("PBKDF2$", StringComparison.Ordinal))
                    {
                        UpgradePassword(username, HashPassword(password));
                    }

                    Console.WriteLine($"[DB] 用户 {username} 登录成功");
                    return true;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[DB] 登录异常: " + ex.GetType().Name + " — " + ex.Message);
                return false;
            }
        }
        // ════════════════════════════════════════════════════════════════
        // ★新增：GetUserId —— 根据用户名获取用户ID
        // 供 Client.cs 在登录成功后设置 UserId 使用
        // 返回: 用户ID，失败返回0
        // ════════════════════════════════════════════════════════════════
        public int GetUserId(string username)
        {
            if (string.IsNullOrEmpty(username)) return 0;

            try
            {
                if (sqlConnection == null)
                {
                    sqlConnection = new SqlConnection(con);
                }
                if (sqlConnection.State != System.Data.ConnectionState.Open)
                {
                    sqlConnection.Open();
                }

                // 注意：如果您的数据库表中主键列名不是 "id"，请将 "id" 替换为实际的列名（例如 "user_id"）
                string sql = "SELECT id FROM dbo.usertable WHERE username = @username";
                using (SqlCommand cmd = new SqlCommand(sql, sqlConnection))
                {
                    cmd.Parameters.AddWithValue("@username", username);
                    object result = cmd.ExecuteScalar();
                    if (result != null && result != DBNull.Value)
                    {
                        return Convert.ToInt32(result);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[DB] GetUserId 异常: " + ex.GetType().Name + " — " + ex.Message);
            }
            return 0;
        }

        // ════════════════════════════════════════════════════════════════
        //  ★新增：对局记录 — 保存、查询列表、查询详情
        // ════════════════════════════════════════════════════════════════

        /// <summary>保存一局对局记录到数据库</summary>
        public bool SaveGameRecord(string hostName, string guestName, int winner, int endReason, string moveList, System.DateTime startTime)
        {
            if (sqlConnection == null || sqlConnection.State != System.Data.ConnectionState.Open) return false;
            try
            {
                string sql = @"INSERT INTO dbo.gamerecord 
                    (host_name, guest_name, winner, end_reason, move_list, start_time, end_time) 
                    VALUES (@host, @guest, @winner, @reason, @moves, @start, @end)";
                using (SqlCommand cmd = new SqlCommand(sql, sqlConnection))
                {
                    cmd.Parameters.AddWithValue("@host", hostName ?? "");
                    cmd.Parameters.AddWithValue("@guest", guestName ?? "");
                    cmd.Parameters.AddWithValue("@winner", winner);
                    cmd.Parameters.AddWithValue("@reason", endReason);
                    cmd.Parameters.AddWithValue("@moves", moveList ?? "");
                    cmd.Parameters.AddWithValue("@start", startTime);
                    cmd.Parameters.AddWithValue("@end", System.DateTime.Now);
                    int rows = cmd.ExecuteNonQuery();
                    Console.WriteLine($"[DB] 对局记录已保存: {hostName} vs {guestName}, winner={winner}");
                    return rows > 0;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[DB] SaveGameRecord 异常: " + ex.Message);
                return false;
            }
        }

        /// <summary>查询指定用户最近50条对局记录，返回编码字符串</summary>
        /// <returns>"id|host|guest|winner|reason|end_time;id|host|guest|winner|reason|end_time;..."</returns>
        public string QueryGameRecords(string userName)
        {
            if (sqlConnection == null || sqlConnection.State != System.Data.ConnectionState.Open) return "";
            try
            {
                string sql = @"SELECT TOP 50 id, host_name, guest_name, winner, end_reason, end_time 
                    FROM dbo.gamerecord 
                    WHERE host_name = @user OR guest_name = @user 
                    ORDER BY end_time DESC";
                using (SqlCommand cmd = new SqlCommand(sql, sqlConnection))
                {
                    cmd.Parameters.AddWithValue("@user", userName ?? "");
                    // ★2026-12-06：先把记录读进内存再逐条判断模式。
                    //   读取器打开期间不能在同一连接上发起别的查询，所以不能边读边判断。
                    var rows = new System.Collections.Generic.List<(int Id, string Text)>();
                    using (SqlDataReader reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            int id = reader.GetInt32(0);
                            string host = reader.GetString(1);
                            string guest = reader.GetString(2);
                            int winner = reader.GetInt32(3);
                            int reason = reader.GetInt32(4);
                            string endTime = reader.IsDBNull(5) ? "" : reader.GetDateTime(5).ToString("yyyy-MM-dd HH:mm");
                            rows.Add((id, $"{id}|{host}|{guest}|{winner}|{reason}|{endTime}"));
                        }
                    }

                    // ★2026-12-06：EX 实时对局的记录暂不支持回放，不在历史记录列表里返回。
                    //   判断依据是走棋记录的格式：EX 每步 6 个字段，经典每步 7 个字段。
                    //   走棋记录通过已有的 QueryGameRecordDetail 取（参数化查询，不拼接 SQL）。
                    var sb = new System.Text.StringBuilder();
                    int skipped = 0;
                    foreach (var row in rows)
                    {
                        string detail = QueryGameRecordDetail(row.Id);
                        // 返回格式 "host|guest|winner|reason|move_list"：走棋记录是最后一个竖线之后的部分
                        int lastBar = detail.LastIndexOf('|');
                        string moveList = lastBar >= 0 ? detail.Substring(lastBar + 1) : "";
                        if (IsEXRecord(moveList)) { skipped++; continue; }

                        if (sb.Length > 0) sb.Append(";");
                        sb.Append(row.Text);
                    }
                    Console.WriteLine($"[DB] 查询用户 {userName} 的对局记录: {sb.ToString().Split(';').Length} 条" +
                                      (skipped > 0 ? $"（已隐藏 {skipped} 条 EX 对局记录）" : ""));
                    return sb.ToString();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[DB] QueryGameRecords 异常: " + ex.Message);
                return "";
            }
        }

        /// <summary>
        /// 判断一条走棋记录是不是 EX 实时对局：EX 每步 6 个字段，经典每步 7 个字段。
        /// 记录为空时按经典处理（空记录不可能是 EX 对局造成的误判来源）。
        /// </summary>
        private static bool IsEXRecord(string moveList)
        {
            if (string.IsNullOrEmpty(moveList)) return false;
            string firstStep = moveList.Split(';')[0];
            if (string.IsNullOrWhiteSpace(firstStep)) return false;
            return firstStep.Split(',').Length == 6;
        }

        /// <summary>查询单条对局记录的走棋序列</summary>
        /// <returns>"f3,4t5,4;f5,2t4,3;..." 格式的走棋字符串</returns>
        public string QueryGameRecordDetail(int gameId)
        {
            if (sqlConnection == null || sqlConnection.State != System.Data.ConnectionState.Open) return "";
            try
            {
                string sql = "SELECT move_list, host_name, guest_name, winner, end_reason FROM dbo.gamerecord WHERE id = @id";
                using (SqlCommand cmd = new SqlCommand(sql, sqlConnection))
                {
                    cmd.Parameters.AddWithValue("@id", gameId);
                    using (SqlDataReader reader = cmd.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            string moves = reader.IsDBNull(0) ? "" : reader.GetString(0);
                            string host = reader.GetString(1);
                            string guest = reader.GetString(2);
                            int winner = reader.GetInt32(3);
                            int reason = reader.GetInt32(4);
                            // 返回格式: "host|guest|winner|reason|move_list"
                            return $"{host}|{guest}|{winner}|{reason}|{moves}";
                        }
                        return "";
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[DB] QueryGameRecordDetail 异常: " + ex.Message);
                return "";
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  ★密码哈希（PBKDF2-SHA256，随机盐）
        //  存储格式：PBKDF2$迭代次数$Base64(salt)$Base64(hash)
        //  兼容历史明文：VerifyPassword 遇到非 PBKDF2$ 前缀时按明文比较，
        //  登录成功后 UpgradePassword 自动升级为哈希。
        // ════════════════════════════════════════════════════════════════
        private const int PasswordIterations = 100000;
        private const int PasswordSaltBytes = 16;
        private const int PasswordHashBytes = 32;

        private static string HashPassword(string password)
        {
            if (password == null) password = "";
            byte[] salt = RandomNumberGenerator.GetBytes(PasswordSaltBytes);
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
                password, salt, PasswordIterations, HashAlgorithmName.SHA256, PasswordHashBytes);
            return $"PBKDF2${PasswordIterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
        }

        private static bool VerifyPassword(string password, string stored)
        {
            if (string.IsNullOrEmpty(stored)) return false;

            // 历史明文密码
            if (!stored.StartsWith("PBKDF2$", StringComparison.Ordinal))
                return string.Equals(stored, password ?? "", StringComparison.Ordinal);

            string[] parts = stored.Split('$');
            if (parts.Length != 4) return false;
            if (!int.TryParse(parts[1], out int iterations) || iterations <= 0) return false;

            try
            {
                byte[] salt = Convert.FromBase64String(parts[2]);
                byte[] expected = Convert.FromBase64String(parts[3]);
                byte[] actual = Rfc2898DeriveBytes.Pbkdf2(
                    password ?? "", salt, iterations, HashAlgorithmName.SHA256, expected.Length);
                return CryptographicOperations.FixedTimeEquals(actual, expected);
            }
            catch
            {
                return false;
            }
        }

        private void UpgradePassword(string username, string newHash)
        {
            try
            {
                if (sqlConnection == null) sqlConnection = new SqlConnection(con);
                if (sqlConnection.State != System.Data.ConnectionState.Open) sqlConnection.Open();

                using (SqlCommand cmd = new SqlCommand(
                    "UPDATE dbo.usertable SET password = @password WHERE username = @username", sqlConnection))
                {
                    cmd.Parameters.AddWithValue("@password", newHash);
                    cmd.Parameters.AddWithValue("@username", username);
                    int rows = cmd.ExecuteNonQuery();
                    Console.WriteLine($"[DB] 已将 {username} 的明文密码升级为 PBKDF2 哈希（{rows} 行）");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[DB] 密码哈希升级失败: " + ex.Message);
            }
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (disposed) return;
            disposed = true;

            if (disposing)
            {
                if (sqlConnection != null)
                {
                    try
                    {
                        if (sqlConnection.State == System.Data.ConnectionState.Open)
                        {
                            sqlConnection.Close();
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("[DB] 关闭数据库连接异常: " + ex.Message);
                    }
                    finally
                    {
                        sqlConnection.Dispose();
                        sqlConnection = null;
                    }
                }
            }
        }

        ~UserData()
        {
            Dispose(false);
        }
    }
}
