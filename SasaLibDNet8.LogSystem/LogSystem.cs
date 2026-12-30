using SasaLib;
using System.Diagnostics;
using System.IO;
namespace SasaLibDNet8.LogSystem
{
    public class LogSystem : IDisposable
    {
        /// <summary>
        /// デリゲート
        /// </summary>
        public Action<string> DelegateSubWriteLine { get; set; }

        /// <summary>
        /// 現在のロギング先フォルダ
        /// </summary>
        public string CurrnetLogFolder { get; private set; }

        /// <summary>
        /// 
        /// </summary>
        public string CurrnetLogFullFileName { get; private set; }

        /// <summary>
        /// ローカル保存先
        /// CurrnetLogFolderに書き込めないときに使用するフォルダ
        /// </summary>
        readonly string LocalLogFolder = System.IO.Path.GetTempPath();

        SasaLib.Logging logging;
        private readonly object operationLock = new object();
        private Task pendingOperation = Task.CompletedTask;
        private Task disposeTask;
        private bool disposed;

        /// <summary>
        /// ログ識別名 
        /// </summary>
        string Identifier = null;


        /// <summary>
        /// あとから指定する表示ﾊﾞｰｼﾞｮﾝ
        /// </summary>
        public string CadDisplayVersion { get; set; }

        /// <summary>
        /// 
        /// </summary>
        public string ToyoAddinVersion { get; set; }


        /// <summary>
        ///
        /// </summary>
        private string DomainName { get; set; }

        /// <summary>
        /// 
        /// </summary>
        private string UserName { get; set; }

        /// <summary>
        /// 
        /// </summary>
        private string UserPassword { get; set; }

        /// <summary>
        /// 
        /// </summary>
        private bool ClsLogon { get; set; }


        /// <summary>
        /// コンストラクタ
        /// </summary>
        /// <param name="logFileFolder">ログ作成フォルダ</param>
        /// <param name="identifier">識別用文字列</param>
        public LogSystem(string logFileFolder, string identifier)
        {
            this.Identifier = identifier;

            this.CurrnetLogFolder = logFileFolder;

            try
            {
                logging = CreateLogging(logFileFolder);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                ReportFailure($"※ログファイルを開けません。{logFileFolder}: {ex.Message}。{LocalLogFolder} を使用します。");
                logging = CreateLogging(LocalLogFolder);
                CurrnetLogFolder = LocalLogFolder;
            }

            WriteLine($"■SasaLib.Logging オブジェクトを 生成しました。CurrnetLogFolder={CurrnetLogFolder},identifier={Identifier}");
        }

        /// <summary>
        /// 受け付け済みのログ出力を完了してからファイルを閉じます。
        /// </summary>
        public void Dispose()
        {
            Task completion;
            lock (operationLock)
            {
                if (!disposed)
                {
                    disposed = true;
                    disposeTask = pendingOperation.ContinueWith(_ => logging.Close(),
                        CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                }
                completion = disposeTask;
            }
            completion.GetAwaiter().GetResult();
        }

        private Task<T> QueueOperation<T>(Func<T> operation)
        {
            lock (operationLock)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                Task<T> next = pendingOperation.ContinueWith(_ => operation(),
                    CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                pendingOperation = next;
                return next;
            }
        }

        private static void ReportFailure(string message)
        {
            Debug.WriteLine(message);
            Console.Error.WriteLine(message);
        }

        /// <summary>
        /// 偽装ログオン情報をクラスフィールドに設定します
        /// </summary>
        /// <param name="DomainName">ドメイン名</param>
        /// <param name="UserName">ユーザー名</param>
        /// <param name="UserPassword">平文パスワード</param>
        /// <param name="ClsLogon">true:の時偽装ログオンを実行、false:の時は偽装ログオン情報は無視し実行中のアカウントを使います</param>
        public void SetClsLogon(string DomainName, string UserName, string UserPassword, bool ClsLogon)
        {
            QueueOperation(() =>
            {
                this.DomainName = DomainName;
                this.UserName = UserName;
                this.UserPassword = UserPassword;
                this.ClsLogon = ClsLogon;
                return true;
            }).GetAwaiter().GetResult();

            WriteLine($"■Log.SetClsLogon(..)呼び出されました。DomainName:{DomainName} UserName:{UserName} ClsLogon:{ClsLogon}");
        }

        /// <summary>
        /// ロギングフォルダ変更
        /// </summary>
        /// <param name="newLoggingFolder"></param>
        /// <returns></returns>
        public bool ChangeLoggingFolder(string newLoggingFolder, out string aaa)
        {
            var result = QueueOperation(() =>
            {
                bool success = ChangeLoggingFolderCore(newLoggingFolder, out string error);
                return (Success: success, Error: error);
            }).GetAwaiter().GetResult();
            aaa = result.Error;
            return result.Success;
        }

        private bool ChangeLoggingFolderCore(string newLoggingFolder, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(newLoggingFolder))
            {
                error = "※Log.ChangeLoggingFolder(..) エラー 引数がまちがっています。";
                ReportFailure(error);
                return false;
            }

            Logging replacement = null;
            try
            {
                if (string.Equals(Path.GetFullPath(newLoggingFolder).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(CurrnetLogFolder).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                {
                    error = WriteLogCore($"■ログ出力先 {CurrnetLogFolder} を引き続き使用します。");
                    if (error != null)
                        ReportFailure(error);
                    return error == null;
                }

                string failure = null;
                using var account = new WithFakeAccount(DomainName, UserName, UserPassword,
                    ClsLogon && !FileFolder.IsLocalPath(newLoggingFolder), () =>
                    {
                        replacement = CreateLogging(newLoggingFolder);
                        failure = replacement.ResultLogRotateWriteLine(
                            FormatMessage($"■{CurrnetLogFolder} から {newLoggingFolder} へ書き込み先を変更します。"),
                            FlashSync: true).GetAwaiter().GetResult();
                    });
                if (failure != null)
                {
                    error = $"※ロギングフォルダ {newLoggingFolder} への書き込みに失敗しました: {failure}";
                    ReportFailure(error);
                    return false;
                }

                logging.Close();
                logging = replacement;
                replacement = null;
                CurrnetLogFolder = newLoggingFolder;
                CurrnetLogFullFileName = logging.GetLogFilePath();
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                error = $"※ロギングフォルダ {newLoggingFolder} への変更に失敗しました: {ex.Message}";
                ReportFailure(error);
                return false;
            }
            finally
            {
                replacement?.Close();
            }
        }

        private Logging CreateLogging(string baseFolder)
        {
            string _addinVer = null;
            string _cadVer = null;
            if (ToyoAddinVersion != null)
                _addinVer = $"({ToyoAddinVersion})";
            if (CadDisplayVersion != null)
                _cadVer = $"({CadDisplayVersion})";
            var logging = new SasaLib.Logging(baseFolder, $"{this.Identifier}{_addinVer}{_cadVer}[{Environment.UserName}].log",
                append: true, fallbackToTemp: false);

            return logging;
        }

        /// <summary>
        /// 一時ファイルを作らず、受付順にログを書き込みます。
        /// </summary>
        /// <param name="Msg">ログメッセージ。</param>
        public void WriteLine(string Msg)
        {
            _ = QueueOperation(() =>
            {
                try
                {
                    string error = WriteLogCore(Msg);
                    if (error == null)
                        return true;

                    string failure = $"※ログ書き込みに失敗しました。{CurrnetLogFolder}: {error}";
                    ReportFailure(failure + Environment.NewLine + Msg);
                    if (!ChangeLoggingFolderCore(LocalLogFolder, out _))
                        return false;

                    string retryError = WriteLogCore(failure + Environment.NewLine + Msg);
                    if (retryError != null)
                        ReportFailure($"※ローカルログへの再書き込みに失敗しました: {retryError}");
                    return retryError == null;
                }
                catch (Exception ex)
                {
                    ReportFailure($"※ログ出力処理で例外が発生しました: {ex}");
                    return false;
                }
            });
        }

        private string FormatMessage(string message)
        {
            return string.IsNullOrWhiteSpace(Identifier) ? message : Identifier + " " + message;
        }

        private string WriteLogCore(string message)
        {
            using var account = new WithFakeAccount(DomainName, UserName, UserPassword,
                ClsLogon && !FileFolder.IsLocalPath(CurrnetLogFolder), () =>
                    (object)logging.ResultLogRotateWriteLine(FormatMessage(message), FlashSync: true)
                        .GetAwaiter().GetResult());
            string error = (string)account.GetResult();
            CurrnetLogFullFileName = logging.GetLogFilePath();
            return error;
        }

        /// <summary>
        /// ファイル作成が可能かを調査する
        /// </summary>
        /// <param name="folderPath"></param>
        /// <returns></returns>
        public bool FileCreateTest(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                return false;

            // フォルダが存在するか確認
            if (!Directory.Exists(folderPath))
                return false;

            string testFilePath = Path.Combine(folderPath, $"test_{Guid.NewGuid()}.tmp");

            try
            {
                // 書き込みテスト：一時ファイル作成
                using (FileStream fs = File.Create(testFilePath, 1, FileOptions.DeleteOnClose))
                {
                    // 書き込みテスト
                    byte[] testBytes = System.Text.Encoding.UTF8.GetBytes("Write Test");
                    fs.Write(testBytes, 0, testBytes.Length);
                    fs.Flush();

                    // 読み取りテスト
                    fs.Seek(0, SeekOrigin.Begin);
                    byte[] buffer = new byte[testBytes.Length];
                    int bytesRead = fs.Read(buffer, 0, buffer.Length);

                    if (bytesRead != testBytes.Length || System.Text.Encoding.UTF8.GetString(buffer) != "Write Test")
                        return false; // 書き込み・読み取り失敗
                }

                // 例外なく成功すれば true
                return true;
            }
            catch
            {
                return false; // 読み書きできなければ false
            }
            finally
            {
                // テストファイルの削除（安全のため）
                try
                {
                    if (File.Exists(testFilePath))
                        File.Delete(testFilePath);
                }
                catch
                {
                    // 削除失敗時は無視
                }
            }
        }

    }
}
