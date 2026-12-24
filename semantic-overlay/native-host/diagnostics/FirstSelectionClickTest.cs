using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace SemanticOverlay.NativeHost
{
    // Selection is set explicitly. This checks the first physical query-button
    // click after foreground loss, not hardware drag selection or client OCR.
    internal static class FirstSelectionClickTest
    {
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
        static T Field<T>(object instance, string name)
        {
            return (T)instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(instance);
        }
        static async Task Click(Point point)
        {
            SetCursorPos(point.X, point.Y);
            mouse_event(2, 0, 0, 0, UIntPtr.Zero);
            mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(100);
        }
        [STAThread] static int Main()
        {
            NativeMethods.SetProcessDPIAware();
            Application.EnableVisualStyles();
            ServiceManager.DisableFloatSizeRestoreForDiagnostics = true;
            int result = 1, calls = 0;
            const string text = "这个方案需要用户反馈。";
            using (var target = new Form { Text = "Synthetic first-click client",
                StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(1400, 40, 850, 900) })
            {
                target.Shown += async delegate
                {
                    try
                    {
                        await Task.Delay(200);
                        using (var card = new SelectionAnalysisForm(null, null,
                            (term, context, detail) => { calls++; return new LookupResponse {
                                lookup_mode = "model", explanation = "用户的意见。" }; },
                            (value, a, b) => new SelectionAnalysisResponse { ok = true,
                                analysis_mode = "model", display_text = value, explanation = "需要用户提出意见。" }))
                        {
                            card.SetAnchor(new Rectangle(1420, 85, 240, 40), target.Handle);
                            for (int trial = 0; trial < 5; trial++)
                            {
                                await Click(target.PointToScreen(new Point(80, target.ClientSize.Height - 30)));
                                NativeMethods.SetForegroundWindow(target.Handle);
                                await Task.Delay(100);
                                if (NativeMethods.GetForegroundWindow() != target.Handle)
                                    throw new Exception("Cannot confirm target before opening diagnostic card");
                                card.OpenText(text, true, "accessibility", "qq");
                                await Task.Delay(250);
                                var source = Field<RichTextBox>(card, "sentence");
                                source.Select(text.IndexOf("反馈"), 2);
                                if (source.SelectedText != "反馈") throw new Exception("Controlled selection failed");
                                NativeRect rect;
                                NativeMethods.GetWindowRect(target.Handle, out rect);
                                await Click(new Point(rect.Left + 80, rect.Bottom - 30));
                                NativeMethods.SetForegroundWindow(target.Handle); await Task.Delay(100); if (NativeMethods.GetForegroundWindow() != target.Handle)
                                    throw new Exception("Cannot confirm diagnostic target foreground");
                                Button button = Field<Button>(card, "explainSelected");
                                Point queryPoint = button.PointToScreen(new Point(button.Width / 2, button.Height / 2));
                                if (!button.Visible || !button.Enabled || source.SelectedText != "反馈")
                                    throw new Exception("First-click prerequisite changed: visible=" + button.Visible +
                                        ", enabled=" + button.Enabled + ", selectionLength=" + source.SelectionLength);
                                if (GetAncestor(WindowFromPoint(queryPoint), 2) != card.Handle)
                                    throw new Exception("First-click diagnostic button occluded by another window");
                                int before = calls;
                                await Click(queryPoint);
                                await Task.Delay(350);
                                if (calls != before + 1 || !Field<TextBox>(card, "termBody").Text.Contains("意见"))
                                    throw new Exception("First physical query click lost on trial " + trial);
                            }
                        }
                        Console.WriteLine("PASS: 5 controlled selections/first physical query clicks after foreground loss; no model calls; drag selection not covered");
                        result = 0;
                    }
                    catch (Exception error) { Console.WriteLine(error); }
                    finally { target.Close(); }
                };
                Application.Run(target);
            }
            return result;
        }
    }
}

