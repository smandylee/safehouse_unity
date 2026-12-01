using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Safehouse.Core;

namespace Safehouse.Data
{
    /// <summary>One help topic. A line that starts with "# " is a heading, with "- " a list item.</summary>
    public sealed class HelpTopic
    {
        public HelpTopic(string id, string screen, IReadOnlyList<string> headings, string title, IReadOnlyList<string> lines)
        {
            Id = id;
            Screen = screen;
            Headings = headings;
            Title = title;
            Lines = lines;
        }

        public string Id { get; }

        /// <summary>The screen it belongs to, as ScreenNavigator names it; "" for the game as a whole.</summary>
        public string Screen { get; }

        /// <summary>The section headings on that screen it explains: each matches any heading that starts with it.</summary>
        public IReadOnlyList<string> Headings { get; }

        public string Title { get; }
        public IReadOnlyList<string> Lines { get; }
    }

    /// <summary>The in-game help, from <c>StreamingAssets/help.json</c>: plain text anyone can correct next to the game.</summary>
    public sealed class HelpBook
    {
        private HelpBook(IReadOnlyList<HelpTopic> topics)
        {
            Topics = topics;
        }

        public IReadOnlyList<HelpTopic> Topics { get; }

        public static HelpBook Load() =>
            Parse(File.ReadAllText(Path.Combine(UnityEngine.Application.streamingAssetsPath, "help.json")));

        public static HelpBook Parse(string json)
        {
            var topics = new List<HelpTopic>();
            foreach (var token in JObject.Parse(json)["topics"] as JArray ?? throw new ValidationException("Help needs topics."))
            {
                topics.Add(new HelpTopic((string)token["id"], (string)token["screen"] ?? "",
                    (token["headings"] as JArray ?? new JArray()).Select(heading => (string)heading).ToList(),
                    (string)token["title"] ?? throw new ValidationException($"Help topic {token["id"]} has no title."),
                    (token["lines"] as JArray ?? throw new ValidationException($"Help topic {token["id"]} has no lines."))
                        .Select(line => (string)line).ToList()));
            }

            if (topics.Count == 0 || topics.Select(topic => topic.Id).Distinct().Count() != topics.Count)
            {
                throw new ValidationException("Help topics need ids of their own.");
            }

            return new HelpBook(topics);
        }

        /// <summary>The topic explaining a section heading on a screen, the longest match first; null if none does.</summary>
        public HelpTopic ForHeading(string screen, string heading) =>
            string.IsNullOrEmpty(heading) ? null : Topics.Where(topic => topic.Screen == screen)
                .SelectMany(topic => topic.Headings.Select(start => (topic, start)))
                .Where(entry => heading.StartsWith(entry.start, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(entry => entry.start.Length).Select(entry => entry.topic).FirstOrDefault();

        /// <summary>The first topic of a screen: what its own ? button opens.</summary>
        public HelpTopic ForScreen(string screen) => Topics.FirstOrDefault(topic => topic.Screen == screen) ?? Topics[0];
    }
}
