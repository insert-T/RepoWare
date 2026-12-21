// WindowDrag.cs  —  partial class extension for MainController
//
// Replaces GUI.DragWindow for the main menu window.
//
// GUI.Window's built-in drag path plus a second clamp after GUI.Window caused the
// returned rect to fight the stored position at the screen edges. This handler owns
// the drag position and follows the pointer directly, clamping to soft bounds: the
// window may extend slightly past the left/right/bottom edges, but never vanishes.
//
// Usage inside MainWindow(), in place of GUI.DragWindow(...):
//     DragMainWindow(new Rect(0f, 0f, width, 43f));
// and in OnGUI do NOT copy the rect returned by GUI.Window back into mainWindowRect.

using Insightware;
using RepoInsighware.Design;
using UnityEngine;

namespace RepoInsighware
{
    public partial class MainController
    {
        private Vector2 windowDragOffset;
        private Vector2 windowDragTarget;

        private void DragMainWindow(Rect handle)
        {
            Event e = Event.current;
            if (e == null)
                return;

            // Called last in MainWindow, so header buttons get the click first and
            // mark the event as used before we see it.
            int id = GUIUtility.GetControlID(FocusType.Passive);

            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (e.button == 0 &&
                        Anim.MenuProgress > 0.999f &&          // not while the open animation plays
                        handle.Contains(e.mousePosition))
                    {
                        GUIUtility.hotControl = id;
                        Vector2 m = GUIUtility.GUIToScreenPoint(e.mousePosition);
                        windowDragOffset = m - new Vector2(mainWindowRect.x, mainWindowRect.y);
                        windowDragTarget = new Vector2(mainWindowRect.x, mainWindowRect.y);
                        e.Use();
                    }
                    break;

                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        Vector2 m = GUIUtility.GUIToScreenPoint(e.mousePosition);
                        // Follow the pointer directly. Time-based smoothing made the
                        // window trail the cursor and compounded stutter when the blur
                        // capture updated; GUI drag events already arrive per frame.
                        windowDragTarget = ClampWindowPosition(m - windowDragOffset);
                        mainWindowRect.x = windowDragTarget.x;
                        mainWindowRect.y = windowDragTarget.y;
                        e.Use();
                    }
                    break;

                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        // Finish exactly under the cursor so there is no final snap.
                        mainWindowRect.x = windowDragTarget.x;
                        mainWindowRect.y = windowDragTarget.y;
                        ClampWindowToScreen();
                        GUIUtility.hotControl = 0;
                        e.Use();
                    }
                    break;
            }
        }
    }
}