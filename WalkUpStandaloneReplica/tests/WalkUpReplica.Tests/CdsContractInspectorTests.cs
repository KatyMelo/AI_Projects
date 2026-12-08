using WalkUpReplica.Core;

namespace WalkUpReplica.Tests
{
    public sealed class CdsContractInspectorTests
    {
        [Fact]
        public void ReadsMetadataWithoutExecutingAndDistinguishesSignatures()
        {
            var path = typeof(Agilent.OpenLAB.Acquisition.AutomationCore.SingleRunParams).Assembly.Location;
            var report = CdsContractInspector.Inspect([path]);
            Assert.Single(report.Assemblies);
            Assert.Equal(64, report.Assemblies[0].Sha256.Length);
            var method = report.Findings.Single(item => item.Type.EndsWith(".SingleRunParams") && item.Method == "set_AcquisitionMethod");
            Assert.Equal(path, Assert.Single(method.Matches));
            var mismatch = report.Findings.Single(item => item.Method == "set_InjectionVolume");
            Assert.Empty(mismatch.Matches);
            Assert.Contains("System.Single", Assert.Single(mismatch.OtherSignatures));
            var staticMethod = report.Findings.Single(item => item.Method == "set_ResultPath");
            Assert.Empty(staticMethod.Matches);
            Assert.Contains("不是公开实例方法", Assert.Single(staticMethod.OtherSignatures));
            var controller = report.Findings.Single(item => item.Method == "SubmitSingleRun");
            Assert.Equal(path, Assert.Single(controller.Matches));
            Assert.Empty(report.Findings.Single(item => item.Method == "set_UserTicket").Matches);
        }

        [Fact]
        public void RejectsInvalidAndDuplicateInputs()
        {
            Assert.Throws<ArgumentException>(() => CdsContractInspector.Inspect([]));
            var path = typeof(CdsContractInspectorTests).Assembly.Location;
            Assert.Throws<ArgumentException>(() => CdsContractInspector.Inspect([path, path]));
            var invalid = Path.Combine(Path.GetTempPath(), $"walkup-invalid-{Guid.NewGuid():N}.dll");
            try
            {
                File.WriteAllText(invalid, "not a managed assembly");
                Assert.Throws<InvalidDataException>(() => CdsContractInspector.Inspect([invalid]));
            }
            finally
            {
                if (File.Exists(invalid)) File.Delete(invalid);
            }
        }
    }
}

namespace Agilent.OpenLAB.Acquisition.AutomationCore
{
    public sealed class SingleRunParams
    {
        static SingleRunParams() => throw new InvalidOperationException("The inspection must never execute target code.");
        public string AcquisitionMethod { set { } }
        public float InjectionVolume { set { } }
        public static void set_ResultPath(string value) { }
    }
    public sealed class RunSubmissionResult { }
}

namespace Agilent.OpenLAB.Acquisition.AutomationInstrument
{
    public interface IInstrumentController
    {
        Agilent.OpenLAB.Acquisition.AutomationCore.RunSubmissionResult SubmitSingleRun(
            Agilent.OpenLAB.Acquisition.AutomationCore.SingleRunParams sample);
    }
}
