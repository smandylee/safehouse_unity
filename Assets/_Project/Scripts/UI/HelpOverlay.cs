using System;
using System.IO;
using System.Linq;
using Safehouse.Core;
using Safehouse.Data;
using UnityEngine;
using UnityEngine.UIElements;

namespace Safehouse.UI
{
    /// <summary>
    /// A screen's help: a ? in its top bar, a small ? beside every section heading that has a topic (put there as the
    /// screen redraws itself), and the window they open. A missing or broken help.json only means there is no help.
    /// </summary>
    public sealed class HelpOverlay
    {
        public const string WindowName = "help-window";
        private const string ButtonClass = "help-dot";

        private static HelpBook _book;
        private static bool _failed;

        private readonly VisualElement _screenRoot;
        private readonly VisualElement _host;
        private readonly string _screen;
        private VisualElement _window;
        private string _topicId;

        private HelpOverlay(VisualElement root, VisualElement host, string screen)
        {
            _screenRoot = root;
            _host = host;
            _screen = screen;
        }

        private static HelpBook Book()
        {
            if (_book == null && !_failed)
            {
                try
                {
                    _book = HelpBook.Load();
                }
                catch (Exception error) when (error is IOException || error is ValidationException
                    || error is Newtonsoft.Json.JsonException || error is UnauthorizedAccessException)
                {
                    _failed = true;
                    Debug.LogWarning("No help: " + error.Message);
                }
            }

            return _book;
        }

        public static HelpOverlay Attach(VisualElement root, string screen)
        {
            var host = root.Q(className: "gear-root");
            if (Book() == null || host == null)
            {
                return null;
            }

            var help = new HelpOverlay(root, host, screen);
            var settings = root.Q<Button>("navtab-settings");
            if (settings != null)
            {
                var button = new Button(() => help.Open(_book.ForScreen(screen).Id)) { name = "button-help", text = "?" };
                button.AddToClassList("help-nav");
                settings.parent.Insert(settings.parent.IndexOf(settings), button);
            }

            root.RegisterCallback<KeyDownEvent>(key =>
            {
                if (key.keyCode == KeyCode.F1)
                {
                    help.Toggle();
                    key.StopPropagation();
                }
                else if (key.keyCode == KeyCode.Escape && help.IsOpen)
                {
                    help.Close();
                    key.StopPropagation();
                }
            }, TrickleDown.TrickleDown);
            root.schedule.Execute(help.MarkHeadings).Every(300);
            return help;
        }

        public bool IsOpen => _window != null;

        public void Toggle()
        {
            if (IsOpen)
            {
                Close();
            }
            else
            {
                Open(_book.ForScreen(_screen).Id);
            }
        }

        public void Close()
        {
            _window?.RemoveFromHierarchy();
            _window = null;
        }

        /// <summary>Puts a ? beside each section heading with a topic, and takes away or turns those that changed.</summary>
        public void MarkHeadings()
        {
            if (_screenRoot.resolvedStyle.display == DisplayStyle.None)
            {
                return;
            }

            foreach (var label in _host.Query<Label>(className: "text-section").ToList())
            {
                var topic = _window != null && _window.Contains(label) ? null : _book.ForHeading(_screen, label.text);
                var dot = label.Q<Button>(className: ButtonClass);
                if (topic == null)
                {
                    dot?.RemoveFromHierarchy();
                    continue;
                }

                // not laid out yet: the next look, a moment later, finds its real size
                var size = label.MeasureTextSize(label.text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined);
                if (float.IsNaN(label.layout.height) || label.layout.height <= 0 || float.IsNaN(size.y) || size.y <= 0)
                {
                    continue;
                }

                if (dot == null)
                {
                    dot = new Button { text = "?" };
                    var made = dot;
                    made.clicked += () => Open((string)made.userData);
                    dot.AddToClassList(ButtonClass);
                    label.style.paddingRight = 24;
                    label.style.overflow = Overflow.Visible;
                    label.Add(dot);
                }

                dot.userData = topic.Id;

                // a label with a child no longer takes its size from its text, so it is given the same size here
                var style = label.resolvedStyle;
                var height = style.paddingTop + size.y + style.paddingBottom;
                label.style.minHeight = height;
                label.style.minWidth = style.paddingLeft + size.x + 24;
                dot.style.left = style.paddingLeft + size.x + 6;
                dot.style.top = (height - 16) / 2;
            }
        }

        public void Open(string topicId)
        {
            _topicId = topicId;
            Close();

            _window = new VisualElement { name = WindowName };
            _window.AddToClassList("help-shade");
            _window.RegisterCallback<PointerDownEvent>(down =>
            {
                if (down.target == _window)
                {
                    Close();
                }
            });

            var panel = new VisualElement();
            panel.AddToClassList("help-panel");
            _window.Add(panel);

            var top = new VisualElement();
            top.AddToClassList("help-top");
            var heading = new Label("HELP");
            heading.AddToClassList("help-heading");
            top.Add(heading);
            top.Add(new VisualElement { style = { flexGrow = 1 } });
            var close = new Button(Close) { name = "help-close", text = "X" };
            close.AddToClassList("btn");
            close.AddToClassList("btn-outline");
            close.AddToClassList("btn-small");
            top.Add(close);
            panel.Add(top);

            var body = new VisualElement();
            body.AddToClassList("help-body");
            panel.Add(body);
            var list = new ScrollView(ScrollViewMode.Vertical);
            list.AddToClassList("help-list");
            body.Add(list);
            var text = new ScrollView(ScrollViewMode.Vertical) { name = "help-text" };
            text.AddToClassList("help-text");
            body.Add(text);

            // this screen's topics first, then the rest of the game's
            foreach (var topic in _book.Topics.OrderBy(entry => entry.Screen == _screen ? 0 : entry.Screen == "" ? 1 : 2))
            {
                var id = topic.Id;
                var row = new Button(() => Open(id)) { text = topic.Title };
                row.AddToClassList("help-topic");
                row.EnableInClassList("help-topic-on", id == _topicId);
                row.EnableInClassList("help-topic-here", topic.Screen == _screen);
                list.Add(row);
            }

            var shown = _book.Topics.FirstOrDefault(topic => topic.Id == _topicId) ?? _book.Topics[0];
            var title = new Label(shown.Title) { name = "help-title" };
            title.AddToClassList("help-title");
            text.Add(title);
            foreach (var line in shown.Lines)
            {
                var label = new Label(line.StartsWith("# ", StringComparison.Ordinal) ? line.Substring(2)
                    : line.StartsWith("- ", StringComparison.Ordinal) ? "·  " + line.Substring(2) : line) { enableRichText = false };
                label.AddToClassList("help-line");
                label.EnableInClassList("help-line-head", line.StartsWith("# ", StringComparison.Ordinal));
                label.EnableInClassList("help-line-item", line.StartsWith("- ", StringComparison.Ordinal));
                text.Add(label);
            }

            _host.Add(_window);
            close.Focus();
        }
    }
}
