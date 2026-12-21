// WindowDrag.cs  —  partial class extension for MainController
//
// Replaces GUI.DragWindow for the main menu window.
//
// Why: GUI.DragWindow moves the window by the raw mouse delta and only hands the new
// rect back at the end of the call. The old code then clamped mainWindowRect AFTER
// GUI.Window, so for a frame the window was drawn outside the screen and then snapped
// back (visible jitter at the edges).
//
// Now the drag position is clamped to the screen at the moment it is computed, so the
// window can never leave the allowed area and there is nothing to snap back.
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
                        e.Use();
                    }
                    break;

                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        Vector2 m = GUIUtility.GUIToScreenPoint(e.mousePosition);
                        mainWindowRect.x = m.x - windowDragOffset.x;
                        mainWindowRect.y = m.y - windowDragOffset.y;
                        ClampWindowToScreen();                  // clamp at the source
                        e.Use();
                    }
                    break;

                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        GUIUtility.hotControl = 0;
                        e.Use();
                    }
                    break;
            }
        }
    }
}