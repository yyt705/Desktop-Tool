using System;
using System.Threading;
using System.Windows.Forms;

namespace DeskFences
{
    internal static class Program
    {
        private const string MutexName = "DeskFences_SingleInstance_Mutex_v1";

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("方糖桌面已经在运行中，请查看右下角系统托盘图标。", AppBrandIcon.BrandDisplayName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                NativeMethods.EnablePerMonitorDpiV2();

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                AppConfig config;
                try { config = AppConfig.Load(); }
                catch (Exception ex)
                {
                    AppConfig recovered = AppConfig.TryLoadBackup();
                    if (recovered != null)
                    {
                        var choice = MessageBox.Show(
                            "检测到主配置文件已损坏，但找到最近的自动备份。\n是否立即从备份恢复所有桌面分区与卡片？\n\n" + ex.Message,
                            AppBrandIcon.BrandDisplayName + " 配置恢复",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Warning,
                            MessageBoxDefaultButton.Button1);
                        if (choice == DialogResult.Yes)
                        {
                            config = recovered;
                            try { config.Save(); } catch { }
                        }
                        else
                        {
                            return;
                        }
                    }
                    else
                    {
                        MessageBox.Show("无法载入分区布局。请检查配置文件后重新启动。\n" +
                            AppConfig.GetConfigPath() + "\n" + ex.Message, AppBrandIcon.BrandDisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                }
                using (var manager = new FenceManager(config)) Application.Run(manager);
            }
        }
    }
}
