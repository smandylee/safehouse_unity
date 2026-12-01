using System;
using System.Threading.Tasks;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Tests.EditMode
{
    /// <summary>
    /// Unity's own HTTPS and WebSocket stack against a real server, named by SAFEHOUSE_LIVE_SERVER. Run by hand
    /// only. It makes no account: everything it sends is meant to be refused.
    /// </summary>
    [Explicit]
    public sealed class LiveServerTests
    {
        private static string Server => Environment.GetEnvironmentVariable("SAFEHOUSE_LIVE_SERVER");

        private static CloudException Fails(Func<Task> work)
        {
            try
            {
                Assert.IsTrue(Task.Run(work).Wait(30000), "timed out");
            }
            catch (AggregateException error) when (error.InnerException is CloudException cloud)
            {
                return cloud;
            }

            Assert.Fail("It was accepted.");
            return null;
        }

        [Test]
        public void ItAnswersOverHttpsAndRefusesAFakeInvite()
        {
            using (var client = new CloudClient(Server))
            {
                StringAssert.StartsWith("https://", client.Server);
                Assert.IsTrue(Task.Run(client.Check).Wait(30000));
                var refused = Fails(() => client.Register("nobody_test", "not-a-real-one", "FAKE"));
                StringAssert.Contains("invite", refused.Message);
            }
        }

        [Test]
        public void TheTableRefusesAFakeSignIn()
        {
            // Unity words a refusal and an unreachable server alike; the next test tells them apart
            Assert.IsNotNull(Fails(() => TableClient.Connect(Server, "fake-token")));
        }

        /// <summary>Makes an account, so only against a server with a throwaway database.</summary>
        [Test]
        public void ASignedInPlayerOpensATableOverWss()
        {
            var invite = Environment.GetEnvironmentVariable("SAFEHOUSE_LIVE_INVITE");
            if (string.IsNullOrEmpty(invite))
            {
                Assert.Ignore("Set SAFEHOUSE_LIVE_INVITE.");
            }

            var answer = Task.Run(async () =>
            {
                using (var client = new CloudClient(Server))
                {
                    var name = "unity_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                    await client.Register(name, "throwaway-pass", invite);
                    await client.Login(name, "throwaway-pass");
                    using (var table = await TableClient.Connect(Server, client.Token))
                    {
                        var got = new TaskCompletionSource<string>();
                        table.Received += message => got.TrySetResult((string)message["type"] + " " + (string)message["role"]);
                        await table.Send(TableProtocol.Open(GmSession.Create(Guid.NewGuid().ToString("N"), "Live", 24, 16, 2)));
                        return await Task.WhenAny(got.Task, Task.Delay(15000)) == got.Task ? got.Task.Result : "no answer";
                    }
                }
            });
            Assert.IsTrue(answer.Wait(60000), "timed out");
            Assert.AreEqual("state gm", answer.Result);
        }
    }
}
