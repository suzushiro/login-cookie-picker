using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CookiePicker;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

// アプリ共通（プロファイル非依存）のプロキシ設定。%LOCALAPPDATA%\CookiePicker\settings.json に保存。
internal sealed class ProxySettings
{
    public bool Enabled { get; set; }
    public string Server { get; set; } = "";   // 例: http://127.0.0.1:8080 / socks5://127.0.0.1:1080 / host:port
    public string Bypass { get; set; } = "";   // 例: localhost;127.0.0.1;*.internal
    public string User { get; set; } = "";     // 認証プロキシ用（任意）
    public string? PasswordProtected { get; set; }  // DPAPI で暗号化したパスワード(base64)

    [JsonIgnore] public string Password { get; set; } = "";  // 平文はメモリ上のみ

    private static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CookiePicker");
    private static string FilePath => Path.Combine(Dir, "settings.json");

    public static ProxySettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new ProxySettings();
            var s = JsonSerializer.Deserialize<ProxySettings>(File.ReadAllText(FilePath)) ?? new ProxySettings();
            s.Password = Unprotect(s.PasswordProtected);
            return s;
        }
        catch
        {
            return new ProxySettings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            PasswordProtected = Protect(Password);
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(FilePath, json, new UTF8Encoding(false));
        }
        catch
        {
            // 保存失敗は致命的ではないので握りつぶす（UI 側で必要なら通知）。
        }
    }

    // WebView2 環境へ渡す起動引数。無効または空なら空文字（＝システム既定の挙動）。
    public string ToBrowserArgs()
    {
        if (!Enabled || string.IsNullOrWhiteSpace(Server)) return "";
        var args = $"--proxy-server={Server.Trim()}";
        if (!string.IsNullOrWhiteSpace(Bypass)) args += $" --proxy-bypass-list={Bypass.Trim()}";
        return args;
    }

    // 認証の宛先照合用にプロキシのホスト名だけ取り出す。
    public string ProxyHost()
    {
        var s = Server.Trim();
        var i = s.IndexOf("://", StringComparison.Ordinal);
        if (i >= 0) s = s[(i + 3)..];
        var slash = s.IndexOf('/');
        if (slash >= 0) s = s[..slash];
        var colon = s.LastIndexOf(':');
        return colon > 0 ? s[..colon] : s;
    }

    private static string? Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return null;
        try
        {
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(bytes);
        }
        catch { return null; }
    }

    private static string Unprotect(string? protectedB64)
    {
        if (string.IsNullOrEmpty(protectedB64)) return "";
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(protectedB64), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch { return ""; }
    }
}

internal sealed class MainForm : Form
{
    private readonly TextBox addressBox = new() { Dock = DockStyle.Fill, PlaceholderText = "https://x.com" };
    private readonly Button goButton = new() { Text = "移動", AutoSize = true };

    private readonly TextBox profileBox = new() { Text = "account-1", Width = 150 };
    private readonly CheckBox inPrivateCheck = new() { Text = "InPrivate", AutoSize = true, Padding = new Padding(6, 3, 0, 0) };
    private readonly Button openSessionButton = new() { Text = "このプロファイルで開く／切替", AutoSize = true };
    private readonly Button proxyButton = new() { Text = "プロキシ設定…", AutoSize = true };

    private readonly Button refreshButton = new() { Text = "Cookie一覧を更新", AutoSize = true, Enabled = false };
    private readonly CheckBox showValueCheck = new() { Text = "値を表示", AutoSize = true, Checked = true, Padding = new Padding(6, 3, 0, 0) };
    private readonly Button exportButton = new() { Text = "cookies.txt を書き出し", AutoSize = true, Enabled = false };
    private readonly Label status = new() { Text = "ブラウザを準備中…", AutoSize = true, Padding = new Padding(8, 4, 0, 0) };

    private readonly TabPage browserPage = new("ブラウザ");
    private WebView2 webView = new() { Dock = DockStyle.Fill };

    private readonly DataGridView cookieGrid = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        AutoGenerateColumns = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false,
        RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells
    };

    // 取得済み Cookie の生データ。表示・コピー・書き出しは常にこの並びと対応させる。
    private List<CoreWebView2Cookie> currentCookies = new();

    private ProxySettings proxy = ProxySettings.Load();
    // プロキシ引数は環境レベルのため、プロセス内では最初に適用した値で固定する。
    private string appliedProxyArgs = "";

    public MainForm()
    {
        Text = "Cookie Picker";
        MinimumSize = new Size(1040, 680);
        Size = new Size(1320, 880);
        StartPosition = FormStartPosition.CenterScreen;

        appliedProxyArgs = proxy.ToBrowserArgs();

        // 1段目: アドレスバー
        var row1 = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row1.Controls.Add(addressBox, 0, 0);
        row1.Controls.Add(goButton, 1, 0);

        // 2段目: プロファイル / InPrivate / プロキシ / 各種操作
        var row2 = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true, Margin = Padding.Empty };
        row2.Controls.Add(new Label { Text = "プロファイル", AutoSize = true, Padding = new Padding(0, 6, 2, 0) });
        row2.Controls.Add(profileBox);
        row2.Controls.Add(inPrivateCheck);
        row2.Controls.Add(openSessionButton);
        row2.Controls.Add(proxyButton);
        row2.Controls.Add(new Label { Text = "｜", AutoSize = true, Padding = new Padding(4, 6, 4, 0) });
        row2.Controls.Add(refreshButton);
        row2.Controls.Add(showValueCheck);
        row2.Controls.Add(exportButton);
        row2.Controls.Add(status);

        var header = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, RowCount = 2, Height = 84, Padding = new Padding(8, 7, 8, 4) };
        header.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        header.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        header.Controls.Add(row1, 0, 0);
        header.Controls.Add(row2, 0, 1);

        browserPage.Controls.Add(webView);
        var cookiesPage = new TabPage("Cookie メタデータ");
        cookiesPage.Controls.Add(cookieGrid);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(browserPage);
        tabs.TabPages.Add(cookiesPage);

        Controls.Add(tabs);
        Controls.Add(header);
        ConfigureGrid();
        ConfigureContextMenu();

        goButton.Click += (_, _) => Navigate();
        addressBox.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) Navigate(); };
        openSessionButton.Click += async (_, _) => await OpenSessionAsync(profileBox.Text, inPrivateCheck.Checked);
        proxyButton.Click += (_, _) => EditProxySettings();
        refreshButton.Click += async (_, _) => await RefreshCookiesAsync();
        showValueCheck.CheckedChanged += (_, _) => RenderGrid();
        exportButton.Click += (_, _) => ExportCookiesTxt();
        cookieGrid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) CopyValue(e.RowIndex); };
        Shown += async (_, _) => await OpenSessionAsync(profileBox.Text, inPrivateCheck.Checked);
    }

    private void ConfigureGrid()
    {
        AddColumn("Name", "名前");
        AddColumn("Value", "値");
        AddColumn("Domain", "Domain");
        AddColumn("Path", "Path");
        AddColumn("Expires", "有効期限");
        AddColumn("Size", "サイズ");
        AddColumn("HttpOnly", "HttpOnly");
        AddColumn("Secure", "Secure");
        AddColumn("SameSite", "SameSite");
    }

    private void AddColumn(string property, string title) => cookieGrid.Columns.Add(new DataGridViewTextBoxColumn
    {
        Name = property,
        HeaderText = title,
        DataPropertyName = property,
        SortMode = DataGridViewColumnSortMode.NotSortable
    });

    private void ConfigureContextMenu()
    {
        var menu = new ContextMenuStrip();
        var copyValue = new ToolStripMenuItem("値をコピー");
        var copyPair = new ToolStripMenuItem("名前=値 をコピー");
        copyValue.Click += (_, _) => { if (cookieGrid.CurrentRow is { } r) CopyValue(r.Index); };
        copyPair.Click += (_, _) => { if (cookieGrid.CurrentRow is { } r) CopyPair(r.Index); };
        menu.Items.Add(copyValue);
        menu.Items.Add(copyPair);
        cookieGrid.ContextMenuStrip = menu;
    }

    // 指定プロファイル（＋InPrivate）で WebView2 を作り直す。
    // ProfileName は生成時のみ指定可能なため、アカウント切替はコントロール再生成で行う。
    // プロキシ引数はプロセス内で固定（appliedProxyArgs）なので、切替時に同じ値で再適用される。
    private async Task OpenSessionAsync(string profileName, bool inPrivate)
    {
        try
        {
            status.Text = "セッションを準備中…";
            refreshButton.Enabled = false;
            exportButton.Enabled = false;
            openSessionButton.Enabled = false;
            currentCookies = new();
            cookieGrid.DataSource = null;

            browserPage.Controls.Remove(webView);
            webView.Dispose();

            webView = new WebView2
            {
                Dock = DockStyle.Fill,
                CreationProperties = new CoreWebView2CreationProperties
                {
                    // 空欄なら既定プロファイル。プロファイルごとに Cookie が完全分離される。
                    ProfileName = string.IsNullOrWhiteSpace(profileName) ? null : profileName.Trim(),
                    IsInPrivateModeEnabled = inPrivate,
                    // アプリ共通のプロキシ（環境レベル）。
                    AdditionalBrowserArguments = appliedProxyArgs
                }
            };
            browserPage.Controls.Add(webView);

            await webView.EnsureCoreWebView2Async();
            webView.CoreWebView2.DocumentTitleChanged += async (_, _) => await RefreshCookiesAsync();
            webView.CoreWebView2.NavigationCompleted += async (_, _) => await RefreshCookiesAsync();
            webView.CoreWebView2.BasicAuthenticationRequested += OnBasicAuthenticationRequested;

            refreshButton.Enabled = true;
            var url = string.IsNullOrWhiteSpace(addressBox.Text) ? "https://x.com" : addressBox.Text.Trim();
            addressBox.Text = url;
            webView.CoreWebView2.Navigate(url);

            var profile = webView.CoreWebView2.Profile;
            var proxyNote = string.IsNullOrEmpty(appliedProxyArgs) ? "" : $"・Proxy: {proxy.Server}";
            status.Text = $"プロファイル「{profile.ProfileName}」{(profile.IsInPrivateModeEnabled ? "（InPrivate・非永続）" : "")}{proxyNote} を開きました";
        }
        catch (Exception ex)
        {
            status.Text = "セッションの初期化に失敗しました";
            MessageBox.Show(
                $"プロファイル名やプロキシ指定に問題があるか、WebView2 Runtime が見つからない可能性があります。\n\n{ex.Message}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            openSessionButton.Enabled = true;
        }
    }

    // 認証プロキシへの資格情報の提供。宛先がプロキシホストと一致する時だけ応答し、
    // サイト自身の Basic 認証にはプロキシ資格情報を渡さない（誤送出防止）。
    private void OnBasicAuthenticationRequested(object? sender, CoreWebView2BasicAuthenticationRequestedEventArgs e)
    {
        if (!proxy.Enabled || string.IsNullOrEmpty(proxy.User)) return;
        try
        {
            var challengeHost = new Uri(e.Uri).Host;
            if (string.Equals(challengeHost, proxy.ProxyHost(), StringComparison.OrdinalIgnoreCase))
            {
                e.Response.UserName = proxy.User;
                e.Response.Password = proxy.Password;
            }
        }
        catch
        {
            // Uri 解析に失敗した場合は何もしない（ブラウザ既定のダイアログに委ねる）。
        }
    }

    private void EditProxySettings()
    {
        using var dialog = new ProxyDialog(proxy);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        var updated = dialog.Result;
        var newArgs = updated.ToBrowserArgs();
        var argsChanged = newArgs != appliedProxyArgs;

        proxy = updated;
        proxy.Save();

        if (argsChanged)
        {
            var r = MessageBox.Show(
                "プロキシのサーバー／バイパス設定を変更しました。\n反映にはアプリの再起動が必要です。今すぐ再起動しますか？",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (r == DialogResult.Yes)
            {
                Application.Restart();
                Environment.Exit(0);
            }
            else
            {
                status.Text = "プロキシ設定を保存しました（再起動後に反映）";
            }
        }
        else
        {
            // 認証情報だけの変更は再起動不要（次の認証要求／再読み込みで有効）。
            status.Text = "プロキシ設定を保存しました";
        }
    }

    private void Navigate()
    {
        if (webView.CoreWebView2 is null) return;
        var input = addressBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(input)) return;
        if (!input.Contains("://", StringComparison.Ordinal)) input = "https://" + input;
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            MessageBox.Show("http:// または https:// のURLを入力してください。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        addressBox.Text = uri.AbsoluteUri;
        webView.CoreWebView2.Navigate(uri.AbsoluteUri);
    }

    private async Task RefreshCookiesAsync()
    {
        if (webView.CoreWebView2 is null) return;
        try
        {
            var cookies = await webView.CoreWebView2.CookieManager.GetCookiesAsync(null);
            currentCookies = cookies
                .OrderBy(c => c.Domain, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            RenderGrid();
            exportButton.Enabled = currentCookies.Count > 0;
        }
        catch (Exception ex)
        {
            status.Text = "Cookie一覧の更新に失敗しました";
            MessageBox.Show(ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void RenderGrid()
    {
        var mask = !showValueCheck.Checked;
        var profileLabel = webView.CoreWebView2?.Profile is { } p ? $"[{p.ProfileName}] " : "";
        var rows = currentCookies.Select(c => new CookieRow(
            c.Name,
            mask ? new string('•', Math.Min(c.Value.Length, 24)) : c.Value,
            c.Domain,
            c.Path,
            FormatExpiration(c),
            (c.Name.Length + c.Value.Length).ToString(CultureInfo.InvariantCulture),
            c.IsHttpOnly ? "true" : "false",
            c.IsSecure ? "true" : "false",
            c.SameSite.ToString())).ToList();

        cookieGrid.DataSource = rows;
        status.Text = mask
            ? $"{profileLabel}{rows.Count} 件（値はマスク中）"
            : $"{profileLabel}{rows.Count} 件（値を表示中・取り扱い注意）";
    }

    private void CopyValue(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= currentCookies.Count) return;
        var value = currentCookies[rowIndex].Value;
        if (string.IsNullOrEmpty(value)) return;
        Clipboard.SetText(value);
        status.Text = $"「{currentCookies[rowIndex].Name}」の値をコピーしました";
    }

    private void CopyPair(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= currentCookies.Count) return;
        var c = currentCookies[rowIndex];
        Clipboard.SetText($"{c.Name}={c.Value}");
        status.Text = $"「{c.Name}=値」をコピーしました";
    }

    private void ExportCookiesTxt()
    {
        if (currentCookies.Count == 0) return;

        var profileName = webView.CoreWebView2?.Profile.ProfileName ?? "default";
        using var dialog = new SaveFileDialog
        {
            Title = "cookies.txt の書き出し",
            Filter = "Netscape cookies (*.txt)|*.txt|すべてのファイル (*.*)|*.*",
            FileName = $"cookies_{profileName}.txt"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        var sb = new StringBuilder();
        sb.AppendLine("# Netscape HTTP Cookie File");
        sb.AppendLine($"# profile: {profileName}");
        sb.AppendLine();

        foreach (var c in currentCookies)
        {
            var domain = c.Domain;
            var includeSub = domain.StartsWith('.') ? "TRUE" : "FALSE";
            var path = string.IsNullOrEmpty(c.Path) ? "/" : c.Path;
            var secure = c.IsSecure ? "TRUE" : "FALSE";
            var expiry = ExpiryUnix(c).ToString(CultureInfo.InvariantCulture);
            var domainField = c.IsHttpOnly ? "#HttpOnly_" + domain : domain;
            sb.Append(domainField).Append('\t')
              .Append(includeSub).Append('\t')
              .Append(path).Append('\t')
              .Append(secure).Append('\t')
              .Append(expiry).Append('\t')
              .Append(c.Name).Append('\t')
              .Append(c.Value).Append('\n');
        }

        try
        {
            File.WriteAllText(dialog.FileName, sb.ToString(), new UTF8Encoding(false));
            status.Text = $"{currentCookies.Count} 件を書き出しました（機密情報につき取り扱い注意）";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static long ExpiryUnix(CoreWebView2Cookie cookie)
    {
        if (cookie.IsSession || cookie.Expires == DateTime.MinValue) return 0;
        try
        {
            return new DateTimeOffset(cookie.Expires.ToUniversalTime()).ToUnixTimeSeconds();
        }
        catch
        {
            return 0;
        }
    }

    private static string FormatExpiration(CoreWebView2Cookie cookie)
    {
        if (cookie.IsSession || cookie.Expires == DateTime.MinValue) return "セッション";
        return cookie.Expires.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss");
    }

    private sealed record CookieRow(string Name, string Value, string Domain, string Path, string Expires, string Size, string HttpOnly, string Secure, string SameSite);
}

// プロキシ設定ダイアログ
internal sealed class ProxyDialog : Form
{
    private readonly CheckBox enabled = new() { Text = "プロキシ経由でアクセスする", AutoSize = true };
    private readonly TextBox server = new() { Width = 320, PlaceholderText = "http://127.0.0.1:8080 / socks5://127.0.0.1:1080" };
    private readonly TextBox bypass = new() { Width = 320, PlaceholderText = "localhost;127.0.0.1;*.internal（任意）" };
    private readonly TextBox user = new() { Width = 320, PlaceholderText = "認証ユーザー（任意）" };
    private readonly TextBox password = new() { Width = 320, UseSystemPasswordChar = true, PlaceholderText = "パスワード（任意・DPAPIで暗号化保存）" };

    // デザイナのコードシリアル化対象から除外（WinForms アナライザ WFO1000 回避）。
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public ProxySettings Result { get; private set; }

    public ProxyDialog(ProxySettings current)
    {
        Result = current;
        Text = "プロキシ設定";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(420, 300);

        enabled.Checked = current.Enabled;
        server.Text = current.Server;
        bypass.Text = current.Bypass;
        user.Text = current.User;
        password.Text = current.Password;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 9, AutoSize = true };
        layout.Controls.Add(enabled);
        layout.Controls.Add(new Label { Text = "サーバー", AutoSize = true, Padding = new Padding(0, 8, 0, 0) });
        layout.Controls.Add(server);
        layout.Controls.Add(new Label { Text = "バイパス（セミコロン区切り）", AutoSize = true, Padding = new Padding(0, 8, 0, 0) });
        layout.Controls.Add(bypass);
        layout.Controls.Add(new Label { Text = "認証ユーザー", AutoSize = true, Padding = new Padding(0, 8, 0, 0) });
        layout.Controls.Add(user);
        layout.Controls.Add(new Label { Text = "パスワード", AutoSize = true, Padding = new Padding(0, 8, 0, 0) });
        layout.Controls.Add(password);

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 44, Padding = new Padding(10) };
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);

        Controls.Add(layout);
        Controls.Add(buttons);
        AcceptButton = ok;
        CancelButton = cancel;

        ok.Click += (_, _) =>
        {
            Result = new ProxySettings
            {
                Enabled = enabled.Checked,
                Server = server.Text.Trim(),
                Bypass = bypass.Text.Trim(),
                User = user.Text.Trim(),
                Password = password.Text
            };
        };
    }
}
