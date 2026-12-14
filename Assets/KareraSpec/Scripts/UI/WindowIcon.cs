using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>Sets the player window icon (taskbar / alt-tab) from the
    /// multi-size .ico generated out of app_icon.png at build time.
    /// The Windows player build does not always embed the PlayerSettings
    /// icon into the exe, so setting WM_SETICON here guarantees the artwork
    /// is what the taskbar shows while the game runs.
    /// Instance based (no static fields) so Unity's domain-reload lifecycle
    /// analysis has nothing to warn about.</summary>
    public class WindowIcon : MonoBehaviour
    {
        const uint WM_SETICON = 0x0080;
        const int ICON_SMALL = 0;
        const int ICON_BIG = 1;
        const uint IMAGE_ICON = 1;
        const uint LR_LOADFROMFILE = 0x0010;

        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr LoadImage(IntPtr hinst, string name, uint type, int cx, int cy, uint load);
        [DllImport("user32.dll")]
        static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        static extern int GetSystemMetrics(int nIndex);

        IntPtr _hIconBig;
        IntPtr _hIconSmall;
        int _tries;
        float _next;

        /// <summary>The window can take a moment to appear, so the icon is
        /// re-applied a few times over the first several seconds.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (Application.platform != RuntimePlatform.WindowsPlayer) return;
            var go = new GameObject("WindowIcon");
            DontDestroyOnLoad(go);
            go.AddComponent<WindowIcon>();
        }

        void Awake()
        {
            var asset = Resources.Load<TextAsset>("Data/appicon");
            if (asset == null || asset.bytes == null || asset.bytes.Length == 0) return;
            try
            {
                string icoPath = Path.Combine(Application.temporaryCachePath, "app_icon.ico");
                File.WriteAllBytes(icoPath, asset.bytes);
                // Load each slot at the system metric size so the title bar /
                // taskbar copy is crisp instead of a scaled 32px image.
                int bigW = GetSystemMetrics(11), bigH = GetSystemMetrics(12);     // SM_CXICON / SM_CYICON
                int smallW = GetSystemMetrics(49), smallH = GetSystemMetrics(50); // SM_CXSMICON / SM_CYSMICON
                _hIconBig = LoadImage(IntPtr.Zero, icoPath, IMAGE_ICON, bigW, bigH, LR_LOADFROMFILE);
                _hIconSmall = LoadImage(IntPtr.Zero, icoPath, IMAGE_ICON, smallW, smallH, LR_LOADFROMFILE);
                if (_hIconSmall == IntPtr.Zero) _hIconSmall = _hIconBig;
                if (_hIconBig == IntPtr.Zero) _hIconBig = _hIconSmall;
            }
            catch (Exception e)
            {
                Debug.LogWarning("Window icon: " + e.Message);
            }
        }

        void Update()
        {
            if (_hIconBig == IntPtr.Zero && _hIconSmall == IntPtr.Zero) return;
            if (_tries >= 40) { enabled = false; return; }
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.25f;
            _tries++;
            Apply(_hIconBig, _hIconSmall);
        }

        static void Apply(IntPtr hBig, IntPtr hSmall)
        {
            var hwnd = FindWindow();
            if (hwnd == IntPtr.Zero) return;
            if (hBig != IntPtr.Zero) SendMessage(hwnd, WM_SETICON, (IntPtr)ICON_BIG, hBig);
            if (hSmall != IntPtr.Zero) SendMessage(hwnd, WM_SETICON, (IntPtr)ICON_SMALL, hSmall);
        }

        static IntPtr FindWindow()
        {
            var active = GetActiveWindow();
            if (active != IntPtr.Zero && BelongsToGame(active)) return active;
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h)) return true;
                if (!BelongsToGame(h)) return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        static bool BelongsToGame(IntPtr hwnd)
        {
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            return pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        }
    }
}
