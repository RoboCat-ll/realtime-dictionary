using System;
using System.Drawing;
using System.Windows.Forms;
using System.Threading.Tasks;

namespace SemanticOverlay.NativeHost
{
    internal sealed partial class OverlayContext
    {
        private DesktopReviewForm desktopReader;
        private bool desktopPicking;
        private Task<string> desktopProbe;

        private async void OpenDesktopReader(bool regionOnly)
        {
            if (desktopPicking) return;
            if (System.Threading.SynchronizationContext.Current == null)
                System.Threading.SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            desktopPicking = true;
            try
            {
                DismissSelectionAction();
                if (MessageClickArmed) DisarmMessageClick("desktop selection");
                IntPtr target = NativeMethods.GetForegroundWindow();
                Screen monitor = Screen.FromPoint(Cursor.Position);
                Point pointer = Cursor.Position;
                if (desktopReader != null && !desktopReader.IsDisposed) desktopReader.Close();
                string selected = "";
                if (regionOnly) await Task.Delay(220);
                else if (target != IntPtr.Zero && !IsOwnWindow(target) &&
                    (desktopProbe == null || desktopProbe.IsCompleted))
                {
                    desktopProbe = Task.Run(() => DesktopSelection.Read(target, pointer));
                    if (await Task.WhenAny(desktopProbe, Task.Delay(1500)) == desktopProbe)
                        selected = await desktopProbe;
                    if (NativeMethods.GetForegroundWindow() != target) return;
                }
                if (dispatcher.IsDisposed) return;
                Bitmap crop = null;
                if (regionOnly)
                {
                    Rectangle bounds = monitor.Bounds;
                    using (var frame = new Bitmap(bounds.Width, bounds.Height))
                    {
                        using (Graphics g = Graphics.FromImage(frame))
                            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
                        using (var picker = new ScanRegionForm(frame, true))
                        {
                            if (picker.ShowDialog() != DialogResult.OK) return;
                            NativeRect r = ScanRegionForm.MapRegion(picker.SelectedRegion,
                                new NativeRect { Right = frame.Width, Bottom = frame.Height });
                            crop = frame.Clone(new Rectangle(r.Left,r.Top,r.Width,r.Height), frame.PixelFormat);
                        }
                    }
                }
                using (Bitmap image = crop)
                {
                    var review = new DesktopReviewForm(services.TranslateCaption);
                    desktopReader = review;
                    review.Explain = delegate(string value) {
                        OpenSelectionResult(value, true, "desktop", true,
                            new Rectangle(Cursor.Position, new Size(1,1)), IntPtr.Zero);
                    };
                    review.Pick = delegate { dispatcher.BeginInvoke(new Action(() => OpenDesktopReader(true))); };
                    review.StartPosition = FormStartPosition.Manual;
                    Rectangle work = monitor.WorkingArea;
                    review.Location = new Point(work.Left+(work.Width-review.Width)/2,
                        work.Top+(work.Height-review.Height)/2);
                    review.Show();
                    if (image != null)
                    {
                        try { selected = await Task.Run(() => services.ReadFrozenRegion(image)); }
                        catch { selected = ""; }
                    }
                    if (!review.IsDisposed) review.Review(selected, image != null);
                }
            }
            catch { if (!dispatcher.IsDisposed) ShowNotice("无法读取屏幕，请检查窗口是否允许截图。", ToolTipIcon.Warning); }
            finally { desktopPicking = false; }
        }
    }

    internal sealed class DesktopReviewForm : Form
    {
        private readonly TextBox source = new TextBox { Multiline=true, ScrollBars=ScrollBars.Vertical,
            Dock=DockStyle.Top, Height=105, ReadOnly=true };
        private readonly TextBox result = new TextBox { Multiline=true, ReadOnly=true,
            ScrollBars=ScrollBars.Vertical, Dock=DockStyle.Fill, BackColor=Color.White };
        private readonly Label hint = new Label { Dock=DockStyle.Top, Height=48, Text="正在本机识别框选文字…" };
        private readonly Button translate = new Button { Text="翻译成中文", AutoSize=true };
        private readonly Button explain = new Button { Text="解释和知识点", AutoSize=true };
        private readonly Button pick = new Button { Text="框选屏幕", AutoSize=true, Enabled=false };
        internal Action<string> Explain;
        internal Action Pick;
        private int revision;
        private bool busy;

        internal DesktopReviewForm(Func<string,CaptionTranslationResponse> request)
        {
            Text="屏幕取词"; TopMost=true; KeyPreview=true;
            Font=new Font("Microsoft YaHei UI",10);
            MinimumSize=new Size(454,345); Size=new Size(530,405); Padding=new Padding(12);
            var row=new FlowLayoutPanel { Dock=DockStyle.Top, AutoSize=true, Padding=new Padding(0,5,0,5) };
            row.Controls.AddRange(new Control[]{translate,explain,pick});
            Controls.Add(result); Controls.Add(row); Controls.Add(source); Controls.Add(hint);
            source.TextChanged += delegate {
                revision++; result.Clear(); UpdateActions();
                hint.Text=source.Text.Length>1000 ? "最多 1000 个字符，请缩短后再提交。" :
                    "点击翻译或解释会将上方文字发送给已配置的模型。";
            };
            KeyDown += delegate(object sender,KeyEventArgs e) { if(e.KeyCode==Keys.Escape) Close(); };
            pick.Click += delegate { Close(); if(Pick!=null) Pick(); };
            explain.Click += delegate {
                string value=source.Text.Trim();
                Close(); if(Explain!=null) Explain(value);
            };
            translate.Click += async delegate {
                string value=source.Text.Trim();
                int ticket=revision;
                busy=true; UpdateActions(); result.Text="正在翻译…";
                string answer;
                try {
                    var response=await Task.Run(() => request(value));
                    answer=response.translation;
                    if(String.IsNullOrWhiteSpace(answer)) throw new InvalidOperationException();
                }
                catch { answer="翻译失败，请检查文字模型配置或网络后重试。"; }
                if(IsDisposed || !IsHandleCreated) return;
                try {
                    BeginInvoke(new Action(delegate {
                        if(IsDisposed) return;
                        if(ticket==revision) result.Text=answer;
                        busy=false; UpdateActions();
                    }));
                } catch(InvalidOperationException) { /* Closed before dispatch. */ }
            };
            UpdateActions();
        }
        private void UpdateActions()
        {
            translate.Enabled=explain.Enabled=!busy && !source.ReadOnly &&
                source.Text.Length<=1000 && !String.IsNullOrWhiteSpace(source.Text);
        }
        internal void Review(string text,bool ocr)
        {
            source.ReadOnly=false; pick.Enabled=true;
            source.Clear(); UpdateActions(); source.Focus();
            if(text!=null && text.Length>1000) {
                hint.Text="超过 1000 个字符，未发送。请重新框选较短内容。";
                return;
            }
            source.Text=(text??"").Trim();
            hint.Text=(source.Text.Length==0 ? "未能读取选区，请按 Ctrl+V 粘贴或点「框选屏幕」。" :
                ocr ? "请核对本机识别结果，可直接修改。" : "已读取选中文字，可直接修改。")+
                "点击翻译或解释才将文字发送给已配置的模型。";
            UpdateActions();
        }
    }
}
