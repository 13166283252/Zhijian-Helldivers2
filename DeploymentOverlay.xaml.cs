using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Hd2Mod;

namespace QuickDeploy
{
    public partial class DeploymentOverlay : UserControl
    {
        private static readonly int[] FrameOrder = { 0, 1, 2, 3, 4, 5, 0 };
        private static readonly int[] FrameEnds = { 583, 791, 1208, 1333, 1541, 1999, 2500 };
        private readonly Stopwatch elapsed = new Stopwatch();
        private readonly DispatcherTimer renderTimer;
        private BitmapImage[] frames;
        private DeploymentProgress pending;
        private long hideAfter = -1;
        private bool running;

        public DeploymentOverlay()
        {
            InitializeComponent();
            renderTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(42) };
            renderTimer.Tick += (sender, args) => RenderProgress();
            Unloaded += (sender, args) => Hide();
        }

        internal Action<DeploymentProgress> Begin()
        {
            if (frames == null)
            {
                frames = new BitmapImage[6];
                for (int index = 0; index < frames.Length; index++)
                {
                    var path = $"/DeploymentFrames/frame-{index + 1:00}.png";
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.UriSource = new Uri("pack://application:,,," + path, UriKind.Absolute);
                    image.EndInit();
                    image.Freeze();
                    frames[index] = image;
                }
            }

            Interlocked.Exchange(ref pending, null);
            Artwork.Source = frames[0];
            Heading.Text = "Deploying mods";
            Detail.Text = "";
            ErrorText.Text = "";
            ErrorPanel.Visibility = Visibility.Collapsed;
            Dismiss.Visibility = Visibility.Collapsed;
            Bar.SetResourceReference(ForegroundProperty, "Accent");
            Bar.Value = 0;
            ShowPhase(new DeploymentProgress(DeploymentPhase.Verify));
            hideAfter = -1;
            IsHitTestVisible = true;
            Visibility = Visibility.Visible;
            running = true;
            elapsed.Restart();
            renderTimer.Start();
            return update => Interlocked.Exchange(ref pending, update);
        }

        internal void Finish(int count, string error = null)
        {
            var latest = Interlocked.Exchange(ref pending, null);
            if (latest != null) ShowPhase(latest);
            running = false;
            Bar.IsIndeterminate = false;
            if (error == null)
            {
                Heading.Text = "Deployment complete";
                PhaseLabel.Text = count == 0 ? "Deployment record updated" : $"{count} file changes applied";
                Detail.Text = $"{elapsed.Elapsed.TotalSeconds:0.0} s elapsed";
                Percentage.Text = "100%";
                Bar.Value = 100;
                Bar.SetResourceReference(ForegroundProperty, "Green");
                IsHitTestVisible = false;
                hideAfter = elapsed.ElapsedMilliseconds + 720;
            }
            else
            {
                Heading.Text = "Deployment failed";
                PhaseLabel.Text = "";
                Detail.Text = "";
                Percentage.Text = "";
                Bar.Value = 0;
                ErrorText.Text = error;
                ErrorPanel.Visibility = Visibility.Visible;
                Dismiss.Visibility = Visibility.Visible;
                Dismiss.Focus();
                renderTimer.Stop();
            }
        }

        private void RenderProgress()
        {
            if (!running)
            {
                if (hideAfter < 0) return;
                if (elapsed.ElapsedMilliseconds >= hideAfter)
                {
                    Hide();
                    return;
                }
            }

            var withinLoop = (elapsed.ElapsedMilliseconds + 450) % FrameEnds[FrameEnds.Length - 1];
            var frame = Array.FindIndex(FrameEnds, end => withinLoop < end);
            Artwork.Source = frames[FrameOrder[frame]];
            var latest = Interlocked.Exchange(ref pending, null);
            if (latest != null) ShowPhase(latest);
        }

        private void ShowPhase(DeploymentProgress progress)
        {
            switch (progress.Phase)
            {
                case DeploymentPhase.Verify: PhaseLabel.Text = "Checking game and mod files"; break;
                case DeploymentPhase.Prepare: PhaseLabel.Text = "Preparing patches and hard links"; break;
                case DeploymentPhase.ApplyFiles: PhaseLabel.Text = "Applying changes"; break;
                case DeploymentPhase.Commit: PhaseLabel.Text = "Saving deployment record"; break;
            }
            Bar.IsIndeterminate = progress.TotalSteps == 0;
            if (progress.TotalSteps > 0)
            {
                var percent = progress.CompletedSteps * 100 / progress.TotalSteps;
                Bar.Value = percent;
                Percentage.Text = $"{percent}%";
            }
            else Percentage.Text = "";
            Detail.Text = progress.TotalFiles == 0 ? "" : $"{progress.ProcessedFiles} / {progress.TotalFiles} files" +
                (string.IsNullOrEmpty(progress.Item) ? "" : " · " + progress.Item);
            Detail.ToolTip = progress.Item;
        }

        private void DismissClicked(object sender, RoutedEventArgs e) => Hide();

        private void Hide()
        {
            renderTimer.Stop();
            elapsed.Stop();
            running = false;
            hideAfter = -1;
            Visibility = Visibility.Collapsed;
        }
    }
}
