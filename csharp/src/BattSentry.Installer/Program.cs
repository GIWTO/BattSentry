using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace BattSentry.Installer;

internal static partial class Program
{
    private const string AppName = "电量哨兵";
    private const string AppId = "BattSentry";
    private const string Version = "1.0.0";
    private const string ExeName = "BattSentry.App.exe";

    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        if (args.Length > 0 && args[0].Equals("/uninstall", StringComparison.OrdinalIgnoreCase))
        {
            PerformUninstall();
            return;
        }

        Application.Run(new ModernInstallerForm());
    }

    private static void PerformUninstall()
    {
        var result = MessageBox.Show(
            $"确定要从电脑中完全卸载 {AppName} 吗？",
            "卸载确认",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (result != DialogResult.Yes) return;

        try
        {
            foreach (var proc in Process.GetProcessesByName("BattSentry.App"))
            {
                try { proc.Kill(); proc.WaitForExit(2000); } catch { }
            }

            using (var runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
            {
                runKey?.DeleteValue(AppId, false);
            }

            string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{AppName}.lnk");
            if (File.Exists(desktopLnk)) File.Delete(desktopLnk);

            string startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "BattSentry");
            if (Directory.Exists(startMenuDir)) Directory.Delete(startMenuDir, true);

            Registry.CurrentUser.DeleteSubKeyTree($@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{AppId}", false);

            string currentExe = Environment.ProcessPath ?? "";
            string installDir = Path.GetDirectoryName(currentExe) ?? "";

            MessageBox.Show($"{AppName} 已成功卸载！", "卸载完成", MessageBoxButtons.OK, MessageBoxIcon.Information);

            if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c timeout /t 1 /nobreak > NUL & rmdir /s /q \"{installDir}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"卸载过程中出现错误: {ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    public sealed class ModernInstallerForm : Form
    {
        private float _scale = 1.0f;
        private TextBox _pathBox = null!;
        private CheckBox _desktopCheck = null!;
        private CheckBox _startupCheck = null!;
        private Button _installBtn = null!;
        private Button _browseBtn = null!;
        private Button _cancelBtn = null!;
        private ProgressBar _progress = null!;
        private Label _statusLabel = null!;
        private Icon? _appIcon;

        public ModernInstallerForm()
        {
            // 加载嵌入图标
            try
            {
                using var iconStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico");
                if (iconStream != null)
                {
                    _appIcon = new Icon(iconStream);
                    Icon = _appIcon;
                }
            }
            catch { }

            SetupModernUi();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // 启用 Windows 11 原生 DWM 平滑圆角 (DWMWCP_ROUND = 2)
            try
            {
                int preference = 2;
                DwmSetWindowAttribute(Handle, 33, ref preference, sizeof(int));
            }
            catch { }
        }

        private int S(int pixel) => (int)Math.Round(pixel * _scale);

        private void SetupModernUi()
        {
            _scale = DeviceDpi / 96.0f;

            Text = $"{AppName} - 安装向导";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            ClientSize = new Size(S(520), S(410));
            BackColor = Color.FromArgb(249, 250, 251); // 现代柔和背景
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

            // 1. 顶部 Header 区域
            var headerPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(92),
                BackColor = Color.White
            };
            headerPanel.Paint += (s, e) =>
            {
                // 绘制底部细分割线
                using var linePen = new Pen(Color.FromArgb(230, 232, 235), 1);
                e.Graphics.DrawLine(linePen, 0, headerPanel.Height - 1, headerPanel.Width, headerPanel.Height - 1);
            };

            // 应用大图标 (48x48)
            var iconBox = new PictureBox
            {
                Location = new Point(S(24), S(20)),
                Size = new Size(S(48), S(48)),
                SizeMode = PictureBoxSizeMode.Zoom
            };
            if (_appIcon != null)
            {
                iconBox.Image = _appIcon.ToBitmap();
            }
            headerPanel.Controls.Add(iconBox);

            var titleLabel = new Label
            {
                Text = AppName,
                Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold),
                ForeColor = Color.FromArgb(25, 30, 36),
                Location = new Point(S(84), S(18)),
                AutoSize = true
            };
            headerPanel.Controls.Add(titleLabel);

            var subLabel = new Label
            {
                Text = "Windows 10/11 极简轻量 · 罗技/2.4G 无线外设电量托盘",
                Font = new Font("Microsoft YaHei UI", 9F),
                ForeColor = Color.FromArgb(115, 125, 138),
                Location = new Point(S(85), S(48)),
                AutoSize = true
            };
            headerPanel.Controls.Add(subLabel);
            Controls.Add(headerPanel);

            // 2. 中间内容面板
            var contentPanel = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(S(28), S(16), S(28), S(16))
            };

            var pathHeaderLabel = new Label
            {
                Text = "安装目标路径:",
                ForeColor = Color.FromArgb(60, 68, 77),
                Location = new Point(S(28), S(110)),
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold)
            };
            Controls.Add(pathHeaderLabel);

            // 路径卡片容器
            int pathCardY = S(134);
            int pathCardW = S(464);
            int pathCardH = S(38);

            string defaultPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs",
                "BattSentry");

            _pathBox = new TextBox
            {
                Text = defaultPath,
                Location = new Point(S(30), pathCardY + S(6)),
                Width = S(360),
                Font = new Font("Segoe UI", 9F),
                BorderStyle = BorderStyle.FixedSingle
            };
            Controls.Add(_pathBox);

            _browseBtn = new Button
            {
                Text = "更改...",
                Location = new Point(S(402), pathCardY + S(3)),
                Width = S(90),
                Height = S(28),
                BackColor = Color.FromArgb(238, 240, 244),
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            _browseBtn.FlatAppearance.BorderColor = Color.FromArgb(215, 220, 228);
            _browseBtn.Click += (s, e) =>
            {
                using var fbd = new FolderBrowserDialog { SelectedPath = _pathBox.Text };
                if (fbd.ShowDialog() == DialogResult.OK)
                {
                    _pathBox.Text = fbd.SelectedPath;
                }
            };
            Controls.Add(_browseBtn);

            // 选项区域
            int optY = S(190);
            _desktopCheck = new CheckBox
            {
                Text = "创建桌面快捷方式",
                Checked = true,
                Location = new Point(S(32), optY),
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 9.5F)
            };
            Controls.Add(_desktopCheck);

            _startupCheck = new CheckBox
            {
                Text = "开机自动启动 (后台静默常驻系统托盘，即时查看电量)",
                Checked = true,
                Location = new Point(S(32), optY + S(32)),
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 9.5F)
            };
            Controls.Add(_startupCheck);

            // 进度条
            _progress = new ProgressBar
            {
                Location = new Point(S(30), S(270)),
                Width = S(460),
                Height = S(8),
                Visible = false
            };
            Controls.Add(_progress);

            _statusLabel = new Label
            {
                Text = "",
                Location = new Point(S(30), S(285)),
                AutoSize = true,
                ForeColor = Color.FromArgb(0, 103, 192),
                Font = new Font("Microsoft YaHei UI", 9F)
            };
            Controls.Add(_statusLabel);

            // 3. 底部按钮区域
            var bottomBar = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = S(65),
                BackColor = Color.FromArgb(243, 244, 246)
            };
            bottomBar.Paint += (s, e) =>
            {
                using var p = new Pen(Color.FromArgb(229, 231, 235), 1);
                e.Graphics.DrawLine(p, 0, 0, bottomBar.Width, 0);
            };

            _cancelBtn = new Button
            {
                Text = "取消",
                Size = new Size(S(95), S(36)),
                Location = new Point(S(398), S(14)),
                BackColor = Color.FromArgb(240, 242, 245),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Microsoft YaHei UI", 9.5F),
                Cursor = Cursors.Hand
            };
            _cancelBtn.FlatAppearance.BorderColor = Color.FromArgb(215, 220, 228);
            _cancelBtn.Click += (s, e) => Close();
            bottomBar.Controls.Add(_cancelBtn);

            _installBtn = new Button
            {
                Text = "立即安装",
                Size = new Size(S(120), S(36)), // 宽达 120 DIP，在 150% 缩放下达 180 像素，字绝不挤！
                Location = new Point(S(268), S(14)),
                BackColor = Color.FromArgb(0, 103, 192), // Windows 11 Accent 蓝
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _installBtn.FlatAppearance.BorderSize = 0;
            _installBtn.Click += async (s, e) => await StartInstallationAsync();
            bottomBar.Controls.Add(_installBtn);

            Controls.Add(bottomBar);
        }

        private async Task StartInstallationAsync()
        {
            string targetDir = _pathBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(targetDir))
            {
                MessageBox.Show("请选择有效的安装目标路径。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _installBtn.Enabled = false;
            _browseBtn.Enabled = false;
            _cancelBtn.Enabled = false;
            _pathBox.ReadOnly = true;

            _progress.Visible = true;
            _progress.Style = ProgressBarStyle.Marquee;
            _statusLabel.Text = "正在解压并部署组件，请稍候...";

            bool createDesktop = _desktopCheck.Checked;
            bool autoStart = _startupCheck.Checked;

            try
            {
                await Task.Run(() =>
                {
                    // 1. 关闭已有进程
                    foreach (var proc in Process.GetProcessesByName("BattSentry.App"))
                    {
                        try { proc.Kill(); proc.WaitForExit(1500); } catch { }
                    }

                    // 2. 解压部署文件
                    if (!Directory.Exists(targetDir))
                    {
                        Directory.CreateDirectory(targetDir);
                    }

                    using var zipStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip");
                    if (zipStream == null)
                    {
                        throw new FileNotFoundException("未在安装包中找到嵌入的程序资源 (payload.zip)");
                    }

                    using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);
                    archive.ExtractToDirectory(targetDir, overwriteFiles: true);

                    // 复制自身为卸载器
                    string uninstallerPath = Path.Combine(targetDir, "Uninstall.exe");
                    string currentExe = Environment.ProcessPath ?? "";
                    if (File.Exists(currentExe))
                    {
                        File.Copy(currentExe, uninstallerPath, overwrite: true);
                    }

                    string appExePath = Path.Combine(targetDir, ExeName);
                    string iconPath = Path.Combine(targetDir, "app.ico");

                    // 3. 桌面快捷方式
                    if (createDesktop)
                    {
                        string desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                        string lnk = Path.Combine(desktopPath, $"{AppName}.lnk");
                        CreateShortcut(lnk, appExePath, targetDir, iconPath, AppName);
                    }

                    // 4. 开始菜单快捷方式
                    string startMenuPrograms = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                    string folder = Path.Combine(startMenuPrograms, "BattSentry");
                    Directory.CreateDirectory(folder);
                    string menuLnk = Path.Combine(folder, $"{AppName}.lnk");
                    CreateShortcut(menuLnk, appExePath, targetDir, iconPath, AppName);

                    // 5. 开机自启
                    using (var runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                    {
                        if (runKey != null)
                        {
                            if (autoStart)
                            {
                                runKey.SetValue(AppId, $"\"{appExePath}\"");
                            }
                            else
                            {
                                runKey.DeleteValue(AppId, false);
                            }
                        }
                    }

                    // 6. 清理旧版 EZ2.4G 遗留的入口，避免出现两个开机启动项 / 两个桌面图标
                    CleanupLegacyInstall();

                    // 7. 注册控制面板卸载项
                    RegisterUninstall(targetDir, uninstallerPath, iconPath);
                });

                _progress.Visible = false;
                _statusLabel.Text = "部署完成！";

                var launchResult = MessageBox.Show(
                    $"{AppName} 已成功安装到你的电脑！\n\n是否立即启动程序？",
                    "安装完成",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information);

                if (launchResult == DialogResult.Yes)
                {
                    string appExePath = Path.Combine(targetDir, ExeName);
                    if (File.Exists(appExePath))
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = appExePath,
                            WorkingDirectory = targetDir,
                            UseShellExecute = true
                        });
                    }
                }

                Close();
            }
            catch (Exception ex)
            {
                _progress.Visible = false;
                _installBtn.Enabled = true;
                _cancelBtn.Enabled = true;
                _browseBtn.Enabled = true;
                _pathBox.ReadOnly = false;
                _statusLabel.Text = "安装失败";
                MessageBox.Show($"安装失败: {ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// 清理旧版 "EZ2.4G" 留下的开机启动项、卸载注册项与快捷方式。
        /// 项目改名后老用户升级，不应同时出现两套入口。
        /// </summary>
        private static void CleanupLegacyInstall()
        {
            const string legacyId = "EZ2.4G";
            const string legacyName = "EZ2.4G 外设电量托盘";

            try
            {
                using (var runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    runKey?.DeleteValue(legacyId, false);
                }

                Registry.CurrentUser.DeleteSubKeyTree(
                    $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{legacyId}",
                    throwOnMissingSubKey: false);

                string legacyDesktop = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    $"{legacyName}.lnk");
                if (File.Exists(legacyDesktop)) File.Delete(legacyDesktop);

                string legacyMenuDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                    legacyId);
                if (Directory.Exists(legacyMenuDir)) Directory.Delete(legacyMenuDir, true);
            }
            catch
            {
                // 旧版清理失败不应阻断安装流程
            }
        }

        private static void RegisterUninstall(string installDir, string uninstallerPath, string iconPath)
        {
            string keyPath = $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{AppId}";
            using var key = Registry.CurrentUser.CreateSubKey(keyPath);
            if (key != null)
            {
                key.SetValue("DisplayName", AppName);
                key.SetValue("DisplayVersion", Version);
                key.SetValue("Publisher", "BattSentry");
                key.SetValue("InstallLocation", installDir);
                key.SetValue("DisplayIcon", iconPath);
                key.SetValue("UninstallString", $"\"{uninstallerPath}\" /uninstall");
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        private static void CreateShortcut(string lnkPath, string targetPath, string workingDir, string iconPath, string description)
        {
            try
            {
                var link = (IShellLinkW)new ShellLink();
                link.SetPath(targetPath);
                link.SetWorkingDirectory(workingDir);
                link.SetDescription(description);
                if (File.Exists(iconPath))
                {
                    link.SetIconLocation(iconPath, 0);
                }
                var file = (IPersistFile)link;
                file.Save(lnkPath, false);
            }
            catch { }
        }
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    internal class ShellLink { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal interface IShellLinkW
    {
        void GetPath(IntPtr pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription(IntPtr pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory(IntPtr pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments(IntPtr pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation(IntPtr pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    internal interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        void IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile(out IntPtr ppszFileName);
    }
}
