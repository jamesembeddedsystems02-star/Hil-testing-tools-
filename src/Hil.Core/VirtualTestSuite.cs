using System.Text;
namespace Hil.Core;
public sealed record TestResult(string Id,string Name,bool Passed,string Evidence);
public static class VirtualTestSuite
{
    public static IReadOnlyList<TestResult> Run()
    {
        var results=new List<TestResult>();
        void Test(string id,string name,Func<(bool,string)> run)
        {
            try { var (pass,evidence)=run(); results.Add(new(id,name,pass,evidence)); }
            catch(Exception e) { results.Add(new(id,name,false,e.Message)); }
        }
        Test("SIM-001","Fixed virtual time",()=>{
            var s=new Simulation(); for(int i=0;i<500;i++)s.Step();
            return (Math.Abs(s.Current.Time-10)<1e-8,$"time={s.Current.Time:F6} s"); });
        Test("ACC-001","Following response",()=>{
            var s=new Simulation(); for(int i=0;i<500;i++)s.Step();
            return (s.Current.EgoSpeed<22.22 && s.Current.Gap>0,$"speed={s.Current.EgoSpeed:F3} m/s; gap={s.Current.Gap:F3} m"); });
        Test("AEB-001","Toy model TTC threshold",()=>{
            var s=new Simulation(); s.Reset(new(20,0,10,20)); var x=s.Step();
            return (x.Mode=="AEB demo" && x.Accel==-6,$"mode={x.Mode}; accel={x.Accel} m/s^2"); });
        Test("FI-001","Radar loss fallback",()=>{
            var s=new Simulation(); s.Step(); s.RadarValid=false; var x=s.Step();
            return (!x.RadarValid && x.Accel==0 && x.Mode=="Radar unavailable",x.Mode); });
        Test("FI-002","Radar recovery",()=>{
            var s=new Simulation(); s.RadarValid=false; s.Step(); s.RadarValid=true; var x=s.Step();
            return (x.RadarValid && x.Mode=="ACC",x.Mode); });
        Test("CFG-001","Reject invalid scenario",()=>{
            try { new Simulation().Reset(new(Gap:-1)); return (false,"Invalid gap accepted"); }
            catch(ArgumentOutOfRangeException) {return (true,"Invalid gap rejected");} });
        Test("SIM-002","Repeatable reset",()=>{
            var s=new Simulation(); var first=s.Step(); s.Reset(); var second=s.Step();
            return (first==second,"First sample equality after reset"); });
        return results;
    }
    public static string ToCsv(IEnumerable<TestResult> results)
    {
        static string Q(string x)=>"\""+x.Replace("\"","\"\"")+"\"";
        var b=new StringBuilder("id,name,result,evidence\n");
        foreach(var r in results) b.AppendJoin(',',Q(r.Id),Q(r.Name),r.Passed?"PASS":"FAIL",Q(r.Evidence)).Append('\n');
        return b.ToString();
    }
}
