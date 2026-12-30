using DailyReflectionTray;

internal static partial class Tests
{
    private static void TestLoginFlow()
    {
        static TextBox Id(Form form) => form.Controls.OfType<TextBox>().Single(box => !box.UseSystemPasswordChar);
        static TextBox Password(Form form) => form.Controls.OfType<TextBox>().Single(box => box.UseSystemPasswordChar);
        static Button Button(Form form, string caption) => form.Controls.OfType<Button>().Single(b => b.Text == caption);
        static bool Shows(Form form, string message) => form.Controls.OfType<Label>().Any(l => l.Text.Contains(message));
        static void Capture(Form form, string name)
        {
            form.Opacity = 0;
            using var bmp = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
            bmp.Save(Path.Combine(Root, name + ".png"));
        }

        var folder = Directory.CreateTempSubdirectory("TrayLoginTest");
        var store = new Storage(folder.FullName);
        var calls = new List<Account>();
        var result = Task.FromResult(false);
        Task<bool> Open(Account account)
        {
            calls.Add(account);
            return result;
        }
        try
        {
            using (var first = new LoginFlow(store, Open))
            {
                first.Initialize();
                var registration = first.Current!;
                Assert(registration.Visible && registration.TopMost && registration.ShowInTaskbar &&
                    Shows(registration, "강사 계정 등록"), "visible first launch");

                Button(registration, "저장").PerformClick();
                Assert(!store.HasAccount && registration.Visible, "reject empty account");
                Id(registration).Text = " teacher01 ";
                Password(registration).Text = " initial ";
                Capture(registration, "FirstRegistration");
                Button(registration, "저장").PerformClick();
                Assert(first.Current == null && calls.Count == 0, "registration returns to tray");
            }

            // A new instance reads the same DPAPI file without relying on in-memory state.
            using (var next = new LoginFlow(new Storage(folder.FullName), Open))
            {
                next.Initialize();
                Assert(next.Current == null && calls.Count == 0, "silent restart");
                next.Edit();
                Capture(next.Current!, "ExistingRegistration");
                next.Current!.Close();
                result = Task.FromException<bool>(new LoginIssue(Site.Explain(401, "LOGIN_FAILED")));
                next.Open().GetAwaiter().GetResult();
                Assert(calls is [{ Id: "teacher01", Password: " initial " }], "restore original credentials");
                var warning = next.Current!;
                Assert(warning.Visible && warning.TopMost && warning.ShowInTaskbar &&
                    Shows(warning, "로그인하지 못했습니다") && Shows(warning, "아이디 또는 비밀번호"), "visible login error");
                Assert(Id(warning).Text == "teacher01" && Password(warning).Text == "", "no password display");
                Capture(warning, "LoginWarning");
                next.Edit();
                next.Open().GetAwaiter().GetResult();
                Assert(calls.Count == 1 && next.Current == warning, "one warning and no automatic retry");
                Id(warning).Text = "teacher02";
                Button(warning, "다시 로그인").PerformClick();
                Assert(calls.Count == 1, "never reuse a password for a different ID");
                Password(warning).Text = "wrong";
                Button(warning, "다시 로그인").PerformClick();
                Assert(calls.Count == 2 && next.Current == warning && warning.Visible &&
                    Password(warning).Text == "" && store.Read()?.Password == " initial ", "bad correction keeps saved credentials");
                Password(warning).Text = " corrected ";
                var pending = new TaskCompletionSource<bool>();
                result = pending.Task;
                Button(warning, "다시 로그인").PerformClick();
                next.Open().GetAwaiter().GetResult();
                Assert(next.Opening && !Password(warning).Enabled && calls.Count == 3, "pending login is not duplicated");
                pending.SetResult(false);
                Application.DoEvents();
                Assert(!next.Opening && next.Current == null && store.Read() is { Id: "teacher02", Password: " corrected " },
                    "corrected login saved once");
            }

            using (var restart = new LoginFlow(new Storage(folder.FullName), Open))
            {
                restart.Initialize();
                Assert(restart.Current == null, "second restart after correction");
                result = Task.FromException<bool>(new LoginIssue(Site.Explain(503, null)));
                restart.Open().GetAwaiter().GetResult();
                var warning = restart.Current!;
                Assert(Shows(warning, "서버 오류") && calls.Last().Password == " corrected ", "outage and restart");
                result = Task.FromResult(false);
                Button(warning, "다시 로그인").PerformClick();
                Assert(restart.Current == null && calls.Count == 5 && calls.Last().Password == " corrected ", "retry saved credentials");
                result = Task.FromResult(true);
                restart.Open().GetAwaiter().GetResult();
                var password = restart.Current!;
                Capture(password, "ChangeRequired");
                Assert(Shows(password, "Chrome에서 비밀번호") && store.HasAccount, "password change preserves registration");
                Password(password).Text = "new password";
                Button(password, "저장").PerformClick();
                Assert(store.Read()?.Password == "new password", "updated password");
            }

            File.WriteAllBytes(Path.Combine(folder.FullName, "account.dat"), [0, 1, 2]);
            using (var corrupt = new LoginFlow(store, Open))
            {
                corrupt.Initialize();
                Assert(corrupt.Current is { Visible: true } && Shows(corrupt.Current, "읽을 수 없습니다"), "unreadable on startup");
            }
            store.Delete();
            using (var scheduled = new LoginFlow(store, Open))
            {
                result = Task.FromResult(false);
                scheduled.Open().GetAwaiter().GetResult();
                var form = scheduled.Current!;
                scheduled.Initialize();
                Assert(scheduled.Current == form && form.TopMost, "first launch during a session");
                Id(form).Text = "teacher03";
                Password(form).Text = "test";
                Button(form, "저장 후 로그인").PerformClick();
                Assert(scheduled.Current == null && calls.Last().Id == "teacher03" && store.Read()?.Id == "teacher03",
                    "first registration resumes requested login");
            }
        }
        finally
        {
            store.Delete();
            folder.Delete();
        }
        Console.WriteLine("PASS first registration, restart, visible warning, retry, persistence, password change and recovery");
    }
}
