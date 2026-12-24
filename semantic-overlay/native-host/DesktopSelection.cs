using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SemanticOverlay.NativeHost
{
    internal static class DesktopSelection
    {
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        private struct GuiInfo {
            public int size, flags;
            public IntPtr active, focus, capture, menuOwner, moveSize, caret;
            public NativeRect caretRect;
        }
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiInfo info);

        internal static string Read(IntPtr target, Point pointer)
        {
            if (target == IntPtr.Zero || NativeMethods.GetForegroundWindow() != target) return "";
            string text = ReadCore(target, pointer, IntPtr.Zero);
            return NativeMethods.GetForegroundWindow()==target ? text : "";
        }

        internal static string ReadCore(IntPtr target, Point pointer, IntPtr control)
        {
            try {
                var assembly = Assembly.LoadFrom(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(),
                    "WPF", "UIAutomationClient.dll"));
                Type element = assembly.GetType("System.Windows.Automation.AutomationElement");
                Type walker = assembly.GetType("System.Windows.Automation.TreeWalker");
                Type pattern = assembly.GetType("System.Windows.Automation.TextPattern");
                var parent = walker.GetMethod("GetParent", new Type[]{element});
                object tree = MessageTextReader.ResolveControlViewWalker(walker);
                object id = pattern.GetField("Pattern").GetValue(null);
                for (int pass=0; pass<3; pass++) {
                    object node;
                    if (control!=IntPtr.Zero)
                        node=element.GetMethod("FromHandle").Invoke(null,new object[]{control});
                    else if (pass==0) node=element.GetProperty("FocusedElement").GetValue(null,null);
                    else if (pass==1) {
                        var info = new GuiInfo { size=Marshal.SizeOf(typeof(GuiInfo)) };
                        if(!GetGUIThreadInfo(0,ref info) || info.focus==IntPtr.Zero ||
                            GetAncestor(info.focus,2)!=target) continue;
                        node=element.GetMethod("FromHandle").Invoke(null,new object[]{info.focus});
                    }
                    else {
                        if(GetAncestor(WindowFromPoint(pointer),2)!=target) return "";
                        var p=Activator.CreateInstance(MessageTextReader.ResolvePointType(element),
                            new object[]{(double)pointer.X,(double)pointer.Y});
                        node=element.GetMethod("FromPoint").Invoke(null,new[]{p});
                    }
                    for(int depth=0;node!=null && depth<9;depth++) {
                        if(control==IntPtr.Zero && NativeMethods.GetForegroundWindow()!=target) return "";
                        object info=element.GetProperty("Current").GetValue(node,null);
                        if((bool)info.GetType().GetProperty("IsPassword").GetValue(info,null)) return "";
                        IntPtr handle=new IntPtr((int)info.GetType().GetProperty("NativeWindowHandle").GetValue(info,null));
                        if(handle!=IntPtr.Zero && GetAncestor(handle,2)!=target) break;
                        object[] args={id,null};
                        if((bool)element.GetMethod("TryGetCurrentPattern").Invoke(node,args)) {
                            Array ranges=(Array)pattern.GetMethod("GetSelection").Invoke(args[1],null);
                            if(ranges!=null && ranges.Length>1) return "";
                            if(ranges!=null && ranges.Length==1) {
                                object range=ranges.GetValue(0);
                                string text=(string)range.GetType().GetMethod("GetText").Invoke(range,new object[]{1001});
                                if(!String.IsNullOrWhiteSpace(text)) return text;
                            }
                        }
                        if(handle==target) break;
                        node=parent.Invoke(tree,new[]{node});
                    }
                    if(control!=IntPtr.Zero) break;
                }
            } catch (Exception error) { System.Diagnostics.Debug.WriteLine(error.GetType().Name); return ""; }
            return "";
        }
    }
}
