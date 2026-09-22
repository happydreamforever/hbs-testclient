using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Hbs.Harness
{
    /// <summary>
    /// Owns a tools/mockserver.py child process. The mock prints one line per
    /// listening socket; those lines gate WaitForListeningAsync.
    /// </summary>
    public sealed class MockProcess : IDisposable
    {
        private readonly Process _process;
        private readonly TaskCompletionSource<bool> _gameListening = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _apiListening = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        public int GamePort { get; private set; }

        public int ApiPort { get; private set; }

        public string ReportPath { get; private set; }

        public Task GameListening
        {
            get { return _gameListening.Task; }
        }

        public Task ApiListening
        {
            get { return _apiListening.Task; }
        }

        private MockProcess(Process process)
        {
            _process = process;
        }

        /// <summary>Locates the repo root (the directory containing tools/mockserver.py).</summary>
        public static string FindRepoRoot()
        {
            string[] candidates = { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
            foreach (string start in candidates)
            {
                string dir = Path.GetFullPath(start);
                while (!string.IsNullOrEmpty(dir))
                {
                    if (File.Exists(Path.Combine(dir, "tools", "mockserver.py")))
                    {
                        return dir;
                    }
                    string parent = Directory.GetParent(dir) == null ? null : Directory.GetParent(dir).FullName;
                    dir = parent;
                }
            }
            throw new InvalidOperationException("repo root with tools/mockserver.py not found (ran from " + AppContext.BaseDirectory + ")");
        }

        public static MockProcess Start(string pythonExe, string repoRoot, int gamePort, int apiPort, string reportPath, bool quiet)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = string.IsNullOrEmpty(pythonExe) ? "python3" : pythonExe;
            psi.Arguments = "tools/mockserver.py --bind 127.0.0.1 --port " + gamePort + " --api --api-port " + apiPort
                + " --report \"" + reportPath + "\"";
            psi.WorkingDirectory = repoRoot;
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;
            Process process = new Process();
            process.StartInfo = psi;
            MockProcess mock = new MockProcess(process);
            process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
            {
                if (e.Data == null)
                {
                    return;
                }
                if (e.Data.Contains("game server listening"))
                {
                    mock._gameListening.TrySetResult(true);
                }
                if (e.Data.Contains("webapi listening"))
                {
                    mock._apiListening.TrySetResult(true);
                }
                if (!quiet)
                {
                    Console.WriteLine("[mock] " + e.Data);
                }
            };
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
            {
                if (e.Data != null && !quiet)
                {
                    Console.WriteLine("[mock!] " + e.Data);
                }
            };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return mock;
        }

        public void Stop()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception)
            {
            }
            try
            {
                _process.WaitForExit(5000);
            }
            catch (Exception)
            {
            }
            _process.Dispose();
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
