using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SoundDesk
{
    internal sealed class HelpSection : Border
    {
        readonly SolidColorBrush fill = new SolidColorBrush();

        internal HelpSection(string title, UIElement content)
        {
            Child = content;
            CornerRadius = new CornerRadius(8);
            BorderThickness = new Thickness(1);
            Background = fill;
            Focusable = true;
            KeyboardNavigation.SetIsTabStop(this, true);
            Surface.Accessible(this, title);
            MouseEnter += delegate { UpdateHighlight(); };
            MouseLeave += delegate { UpdateHighlight(); };
            IsKeyboardFocusedChanged += delegate { UpdateHighlight(); };
            UpdateHighlight();
        }

        void UpdateHighlight()
        {
            var highlighted = IsMouseOver || IsKeyboardFocused;
            BorderBrush = Surface.Brush(IsKeyboardFocused ? Surface.Accent : highlighted ? "#888D89" : Surface.Divider);
            Surface.Transition(fill, Surface.Brush(highlighted ? Surface.Hover : Surface.Panel),
                160, IsLoaded && Surface.AllowsMotion(this));
        }

        protected override AutomationPeer OnCreateAutomationPeer() { return new SectionPeer(this); }

        sealed class SectionPeer : FrameworkElementAutomationPeer
        {
            internal SectionPeer(HelpSection owner) : base(owner) { }
            protected override AutomationControlType GetAutomationControlTypeCore() { return AutomationControlType.Group; }
            protected override string GetClassNameCore() { return "Group"; }
        }
    }
}
