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

                // The tests run from bin/<configuration>/<framework>; the application is built with the same two names. The name made
                // from TargetFrameworkAttribute lacked "-windows", so the test looked in a folder that does not exist (stage 11).
                string testFolder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
                string framework = Path.GetFileName(testFolder);
                string configuration = Path.GetFileName(Path.GetDirectoryName(testFolder)!);

                string mainModule = Path.GetFullPath($"../../../../Huherko.FakeSmtp.Desktop/bin/{configuration}/{framework}/Huherko.FakeSmtp.Desktop.dll", testFolder);
                Assert.True(File.Exists(mainModule), $"The application is not built: {mainModule}");
                args.Insert(0, mainModule);

            }

            var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token;
            string dbPath = Path.GetTempFileName();
            File.Delete(dbPath);

            args.AddRange(new[] {
                $"--db={dbPath}", "--nousersettings"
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
            public int SmtpPortNumber { get; set; }

            public int ImapPortNumber { get; set; }
        }
    }



}

