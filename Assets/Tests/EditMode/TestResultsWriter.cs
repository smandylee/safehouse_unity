using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace Safehouse.Tests
{
    /// <summary>
    /// Dev-only: writes every Test Runner run's summary to Logs/test-results.txt, so tests run inside an open
    /// Editor (the Test Runner window, or an agent over Unity MCP) can be checked without batchmode - which
    /// refuses to open a project the Editor already has open. Registered on every domain reload, so a PlayMode
    /// run's result still lands after entering and leaving Play Mode.
    /// </summary>
    [InitializeOnLoad]
    public static class TestResultsWriter
    {
        public const string ResultsPath = "Logs/test-results.txt";

        static TestResultsWriter()
        {
            ScriptableObject.CreateInstance<TestRunnerApi>().RegisterCallbacks(new Callbacks());
        }

        [MenuItem("Safehouse/Run EditMode Tests (dev)")]
        public static void RunEditMode() => Run(TestMode.EditMode);

        [MenuItem("Safehouse/Run PlayMode Tests (dev)")]
        public static void RunPlayMode() => Run(TestMode.PlayMode);

        public static void Run(TestMode mode)
        {
            if (File.Exists(ResultsPath))
            {
                File.Delete(ResultsPath);
            }

            ScriptableObject.CreateInstance<TestRunnerApi>().Execute(new ExecutionSettings(new Filter { testMode = mode }));
        }

        private sealed class Callbacks : ICallbacks
        {
            public void RunStarted(ITestAdaptor testsToRun) { }
            public void TestStarted(ITestAdaptor test) { }
            public void TestFinished(ITestResultAdaptor result) { }

            public void RunFinished(ITestResultAdaptor result)
            {
                var text = new StringBuilder();
                text.AppendLine($"total={result.PassCount + result.FailCount + result.SkipCount + result.InconclusiveCount} " +
                                $"passed={result.PassCount} failed={result.FailCount} skipped={result.SkipCount}");
                Collect(result, text);
                Directory.CreateDirectory(Path.GetDirectoryName(ResultsPath));
                File.WriteAllText(ResultsPath, text.ToString());
            }

            private static void Collect(ITestResultAdaptor node, StringBuilder text)
            {
                if (!node.HasChildren && node.TestStatus == TestStatus.Failed)
                {
                    text.AppendLine("FAIL " + node.FullName);
                    text.AppendLine("  " + node.Message);
                }

                foreach (var child in node.Children)
                {
                    Collect(child, text);
                }
            }
        }
    }
}
