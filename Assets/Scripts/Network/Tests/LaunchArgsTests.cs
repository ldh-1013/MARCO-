using Marco.Network.Lobby;
using NUnit.Framework;

namespace Marco.Network.Tests
{
    // [12-02] 같은 PC 두 창 테스트용 실행 인자. 인자가 없으면 지금까지와 똑같이 동작해야 한다(Mode.None).
    public class LaunchArgsTests
    {
        [Test]
        public void NoArguments_IsUnchangedBehaviour()
        {
            var r = LaunchArgs.Parse(new[] { "MARCO.exe" });
            Assert.AreEqual(LaunchArgs.Mode.None, r.Mode);
            Assert.IsNull(r.Name);
            Assert.IsFalse(r.HasScreenArgs);
            Assert.AreEqual(LaunchArgs.Mode.None, LaunchArgs.Parse(null).Mode);
            // the existing "-profile" argument is not ours
            Assert.AreEqual(LaunchArgs.Mode.None, LaunchArgs.Parse(new[] { "MARCO.exe", "-profile", "A", "-force-d3d11" }).Mode);
        }

        [Test]
        public void Host_WithNameAndWindowArgs()
        {
            var r = LaunchArgs.Parse(new[] { "MARCO.exe", "-host", "-name", "Host", "-screen-fullscreen", "0", "-screen-width", "1280", "-screen-height", "720" });
            Assert.AreEqual(LaunchArgs.Mode.Host, r.Mode);
            Assert.AreEqual("Host", r.Name);
            Assert.IsTrue(r.HasScreenArgs);
        }

        [Test]
        public void Client_DefaultsToLocalhost_AndTakesAnIp()
        {
            Assert.AreEqual("127.0.0.1", LaunchArgs.Parse(new[] { "MARCO.exe", "-client" }).Ip);
            var r = LaunchArgs.Parse(new[] { "MARCO.exe", "-client", "-ip", "192.168.0.7:7770", "-name", "Client" });
            Assert.AreEqual(LaunchArgs.Mode.Client, r.Mode);
            Assert.AreEqual("192.168.0.7:7770", r.Ip);
            Assert.AreEqual("Client", r.Name);
        }

        [Test]
        public void HostWinsOverClient_AndMissingValuesAreIgnored()
        {
            Assert.AreEqual(LaunchArgs.Mode.Host, LaunchArgs.Parse(new[] { "x", "-client", "-host" }).Mode);
            Assert.AreEqual(LaunchArgs.Mode.Host, LaunchArgs.Parse(new[] { "x", "-host", "-client" }).Mode);
            var r = LaunchArgs.Parse(new[] { "x", "-client", "-ip" });
            Assert.AreEqual("127.0.0.1", r.Ip, "-ip without a value keeps the default");
            Assert.IsNull(LaunchArgs.Parse(new[] { "x", "-host", "-name" }).Name);
        }
    }
}
