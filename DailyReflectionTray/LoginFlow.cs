namespace DailyReflectionTray;

// A single editor serves startup, scheduled opens, tests and manual retries.
internal sealed class LoginFlow(Storage store, Func<Account, Task<bool>> openChrome) : IDisposable
{
    internal AccountDialog? Current { get; private set; }
    internal bool Opening { get; private set; }
    private bool disposed;

    internal void Initialize()
    {
        if (Opening || Current != null) return;
        if (Read(out var error) == null) Show(null, false, error);
    }

    internal void Edit()
    {
        if (Current != null) { Current.Raise(); return; }
        if (Opening || disposed) return;
        var saved = Read(out var error);
        Show(saved?.Id, false, error);
    }

    private Account? Read(out string? error)
    {
        error = null;
        try { return store.Read(); }
        catch
        {
            error = "저장한 계정을 읽을 수 없습니다. 이 PC에서 강사 계정을 다시 등록해 주세요.";
            return null;
        }
    }

    private void Show(string? id, bool login, string? warning, bool change = false)
    {
        if (Current == null)
        {
            Current = new AccountDialog(store, id, (account, replace) => _ = Login(account, replace));
            Current.FormClosed += (_, _) => Current = null;
        }
        Current.Present(login, warning, change);
    }

    internal Task Open()
    {
        if (disposed || Opening) return Task.CompletedTask;
        if (Current != null)
        {
            Current.RequestLogin();
            return Task.CompletedTask;
        }
        var saved = Read(out var error);
        if (saved != null) return Login(saved, false);
        Show(null, true, error);
        return Task.CompletedTask;
    }

    private async Task Login(Account account, bool replace)
    {
        if (Opening || disposed) return;
        Opening = true;
        Current?.SetBusy(true);
        try
        {
            bool change = await openChrome(account);
            if (disposed) return;
            if (change)
            {
                Show(account.Id, false, "Chrome에서 비밀번호를 먼저 변경한 뒤 이 창에 새 비밀번호를 입력해 저장해 주세요.", change: true);
                return;
            }

            // Never replace a working registration with a failed correction.
            if (replace)
            {
                try { store.Save(account); }
                catch
                {
                    Show(account.Id, false, "로그인했지만 계정을 저장하지 못했습니다. 폴더 권한을 확인하고 다시 저장해 주세요.");
                    return;
                }
            }
            Current?.Close();
        }
        catch (Exception) when (disposed) { }
        catch (Exception ex)
        {
            var message = ex switch
            {
                LoginIssue issue => issue.Message,
                System.Text.Json.JsonException => "사이트 응답 형식을 확인할 수 없습니다. 잠시 후 다시 시도해 주세요.",
                _ => "Chrome이나 사이트에 연결하지 못했습니다. 인터넷 연결과 Chrome 설치 상태를 확인해 주세요."
            };
            Show(account.Id, true, message);
        }
        finally
        {
            Opening = false;
            Current?.SetBusy(false);
        }
    }

    public void Dispose()
    {
        disposed = true;
        Current?.Close();
    }
}
