using Medallion.Shell;
using Microsoft.VisualStudio.TestPlatform.TestHost;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Xunit;
namespace Huherko.FakeSmtp.Desktop.Tests
{
    public class LaunchTests
    {
        private readonly ITestOutputHelper output;

        public LaunchTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        [Fact]
        public void LaunchAndCheckUILoaded()
        {
            RunE2ETest(ctx =>
            {
                using HttpClient client = new() { BaseAddress = ctx.BaseUrl, Timeout = TimeSpan.FromSeconds(20) };
                System.Net.HttpStatusCode Status(string path) => client.GetAsync(path).GetAwaiter().GetResult().StatusCode;

                Assert.Equal(System.Net.HttpStatusCode.OK, Status("api/health"));
                // Nobody is signed in: the panel's address is open to every program on this computer.
                Assert.Equal(System.Net.HttpStatusCode.Unauthorized, Status("api/Version"));

                string page = client.GetStringAsync("/").GetAwaiter().GetResult();
                Match script = Regex.Match(page, "<script[^>]*type=\"module\"[^>]*src=\"([^\"]+)\"");
                Assert.True(script.Success, "The start page does not load the panel's script.");
                Assert.Equal(System.Net.HttpStatusCode.OK, Status(script.Groups[1].Value));
            });
        }


        /// <summary>Two copies at the same time: each has its own free port and its own data, and both listen on this computer only.</summary>
        [Fact]
        public void TwoInstancesInParallel_HaveSeparateAddressesAndData()
        {
            RunE2ETest(first => RunE2ETest(second =>
            {
                Assert.NotEqual(first.BaseUrl, second.BaseUrl);
                foreach (E2ETestContext ctx in new[] { first, second })
                {
                    using HttpClient client = new() { BaseAddress = ctx.BaseUrl, Timeout = TimeSpan.FromSeconds(20) };
                    Assert.Equal(System.Net.HttpStatusCode.OK, client.GetAsync("api/health").GetAwaiter().GetResult().StatusCode);
                    Assert.Contains("127.0.0.1", ctx.ListeningLine);
                }
            }));
        }

        /// <summary>The desktop application has no option for the web address, so it cannot be opened to the network by a shortcut or a script.</summary>
        [Theory]
        [InlineData("--urls=http://0.0.0.0:0", "urls")]
        [InlineData("--no-such-option", "no-such-option")]
        [InlineData("--messagestokeep=many", "NumberOfMessagesToKeep")]
        public void InvalidOption_IsRefusedAndNothingListens(string option, string expected)
        {
            string db = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            var start = new ProcessStartInfo("dotnet") { RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = Path.GetFullPath("../../../../Huherko.FakeSmtp.Desktop") };
            foreach (string arg in new[] { FindApplication(), $"--db={db}", "--nousersettings", "--smtpport=0", "--imapport=0", option })
            {
                start.ArgumentList.Add(arg);
            }

            var text = new System.Text.StringBuilder();
            using var refused = new ManualResetEventSlim();
            void Add(string? line)
            {
                lock (text)
                {
                    text.AppendLine(line);
                    if (line?.Contains(expected, StringComparison.OrdinalIgnoreCase) == true)
                    {
                        refused.Set();
                    }
                }
            }

            using Process process = Process.Start(start)!;
            process.OutputDataReceived += (_, e) => Add(e.Data);
            process.ErrorDataReceived += (_, e) => Add(e.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try
            {
                bool found = refused.Wait(TimeSpan.FromSeconds(60));
                Thread.Sleep(3000); // time for a listener that must not appear; the error window stays open until somebody closes it
                string all;
                lock (text)
                {
                    all = text.ToString();
                }

                output.WriteLine(all);
                Assert.True(found, "The refusal does not name the option.");
                Assert.DoesNotContain("is listening on port", all);
                Assert.DoesNotContain("Now listening on", all);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                    process.WaitForExit(10000);
                }

                File.Delete(db);
            }
        }

        private static string FindApplication()
        {
            // The tests run from bin/<configuration>/<framework>; the application is built with the same two names. The name made
            // from TargetFrameworkAttribute lacked "-windows", so the test looked in a folder that does not exist (stage 11).
            string testFolder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            string framework = Path.GetFileName(testFolder);
            string configuration = Path.GetFileName(Path.GetDirectoryName(testFolder)!);

            string mainModule = Path.GetFullPath($"../../../../Huherko.FakeSmtp.Desktop/bin/{configuration}/{framework}/Huherko.FakeSmtp.Desktop.dll", testFolder);
            Assert.True(File.Exists(mainModule), $"The application is not built: {mainModule}");
            return mainModule;
        }

        protected void RunE2ETest(Action<E2ETestContext> test)
        {

            string? workingDir = Environment.GetEnvironmentVariable("FAKESMTP_E2E_WORKINGDIR");
            string? binary = Environment.GetEnvironmentVariable("FAKESMTP_E2E_BINARY");
            List<string> args = Environment.GetEnvironmentVariable("FAKESMTP_E2E_ARGS")?.Split("\n", StringSplitOptions.RemoveEmptyEntries)
                ?.ToList() ?? new List<string>();

            if (string.IsNullOrEmpty(workingDir))
            {
                workingDir = Path.GetFullPath("../../../../Huherko.FakeSmtp.Desktop");
            }
            else
            {
                workingDir = Path.GetFullPath(workingDir);
            }

            if (string.IsNullOrEmpty(binary))
            {
                binary = "dotnet";

                args.Insert(0, FindApplication());

            }

            var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token;
            string dbPath = Path.GetTempFileName();
            File.Delete(dbPath);

            args.AddRange(new[] {
                $"--db={dbPath}", "--nousersettings", "--smtpport=0", "--imapport=0", "--pop3port=0"
            }.Where(a => a != ""));


            output.WriteLine("Args: " + string.Join(" ", args.Select(a => $"\"{a}\"")));

            using (Command serverProcess = Command.Run(binary, args,
                       o => o.DisposeOnExit(false).WorkingDirectory(workingDir).CancellationToken(timeout)))
            {
                CancellationTokenSource cancellationTokenSource = new CancellationTokenSource();
                CancellationToken token = cancellationTokenSource.Token;

                try
                {
                    IEnumerator<string> serverOutput = serverProcess.GetOutputAndErrorLines().GetEnumerator();

                    Uri? baseUrl = null;
                    string listeningLine = "";
                    int? smtpPortNumber = null;
                    int? imapPortNumber = null;


                    while ((baseUrl == null || !smtpPortNumber.HasValue || !imapPortNumber.HasValue) && serverOutput.MoveNext())
                    {
                        string newLine = serverOutput.Current;
                        output.WriteLine(newLine);

                        if (newLine.Contains("Now listening on: http://"))
                        {
                            // Handle both IPv4 (http://localhost:5000) and IPv6 (http://[::]:80) formats
                            int portNumber = int.Parse(Regex.Replace(newLine, @".*http://[^\s]+:(\d+)", "$1"));
                            baseUrl = new Uri($"http://localhost:{portNumber}");
                            listeningLine = newLine;
                        }

                        if (newLine.Contains("SMTP Server is listening on port"))
                        {
                            smtpPortNumber = int.Parse(Regex.Replace(newLine, @".*SMTP Server is listening on port (\d+).*", "$1"));
                        }

                        if (newLine.Contains("IMAP Server is listening on port"))
                        {
                            imapPortNumber = int.Parse(Regex.Replace(newLine, @".*IMAP Server is listening on port (\d+).*", "$1"));
                        }

                        if (newLine.Contains("Application started. Press Ctrl+C to shut down."))
                        {
                            throw new Exception($@"Startup completed but did not catch variables from startup output:
                            baseUrl:{baseUrl}
                            smtpPortNumber: {smtpPortNumber}
                            imapPortNumber: {imapPortNumber}");
                        }
                    }


                    var task = Task.Run(() =>
                    {
                        while (serverOutput.MoveNext())
                        {
                            var newLine = serverOutput.Current;
                            output.WriteLine(newLine);
                        }

                        return Task.CompletedTask;
                    }, token);

                    Assert.False(serverProcess.Process.HasExited, "Server process failed");


                    test(new E2ETestContext
                    {
                        BaseUrl = baseUrl!,
                        ListeningLine = listeningLine,
                        SmtpPortNumber = smtpPortNumber!.Value,
                        ImapPortNumber = imapPortNumber!.Value
                    });
                }
                finally
                {
                    serverProcess.TrySignalAsync(CommandSignal.ControlC).Wait();
                    serverProcess.StandardInput.Close();
                    if (!serverProcess.Process.WaitForExit(5000))
                    {
                        serverProcess.Kill();
                        output.WriteLine("E2E process didn't exit!");
                    }

                    cancellationTokenSource.Cancel();
                }
            }
        }

        public class E2ETestContext
        {
            public required Uri BaseUrl { get; set; }
            public string ListeningLine { get; set; } = "";
            public int SmtpPortNumber { get; set; }

            public int ImapPortNumber { get; set; }
        }
    }



}

