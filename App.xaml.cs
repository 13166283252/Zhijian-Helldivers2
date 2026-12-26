using System;
using System.IO;
using System.Threading;
using System.Windows;

namespace QuickDeploy
{
    public partial class App : Application
    {
        private Mutex instance;
        private bool ownsInstance;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            if (e.Args.Length == 2 && (e.Args[0] == "--self-test" || e.Args[0] == "--self-test-interrupt"))
            {
                string root = null;
                try
                {
                    var selected = Hd2Mod.LocalFiles.CheckPath(e.Args[1]);
                    if (!Directory.Exists(selected) || Directory.GetFileSystemEntries(selected).Length != 0)
                        throw new IOException("自测需要一个已创建的空目录。");
                    root = selected;
                    if (e.Args[0] == "--self-test-interrupt")
                    {
                        SelfTest.LeaveInterruptedFixture(root);
                        Environment.Exit(86);
                    }
                    SelfTest.Run(root);
                    Shutdown(0);
                }
                catch (Exception error)
                {
                    if (root != null) File.WriteAllText(Path.Combine(root, "result.txt"), error.ToString());
                    Shutdown(1);
                }
                return;
            }

            try
            {
                instance = new Mutex(true, "Local\\Zhijian-Mod-Manager", out ownsInstance);
                if (!ownsInstance) { MessageBox.Show("离线版已打开。"); Shutdown(); return; }
                var home = Hd2Mod.AppPaths.PrepareHome();
                Hd2Mod.Library.RecoverProfile(home, prompt => MessageBox.Show(prompt, "至简 · 恢复配置",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);
                MainWindow = new MainWindow(home);
                MainWindow.Show();
            }
            catch (OperationCanceledException) { Shutdown(); }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "至简 · HD2 MOD 管理器");
                Shutdown(1);
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (ownsInstance) instance.ReleaseMutex();
            instance?.Dispose();
            base.OnExit(e);
        }
    }
}

