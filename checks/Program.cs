using System.Text.Json;
using SE2LaserPowerTransmission.Electrical;

var limits = JsonSerializer.Deserialize<Limits>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "balance.json")),
    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
var model = new Allocation(limits);
int count = 0;
void Equal(decimal expected, decimal value, string name)
{
    if (Math.Abs(expected - value) > 0.000000001m) throw new Exception($"{name}: expected {expected}, got {value}");
    count++;
}
foreach (var (km, output) in new (decimal, decimal)[]{(0,45),(5,43.5m),(10,42),(20,39),(30,36),(40,33),(50,30),(50.001m,0)})
{
    Equal(output, 50 * model.Efficiency(km,false), $"vacuum {km}");
    Equal(output * .9m, 50 * model.Efficiency(km,true), $"manual atmosphere {km}");
}
var pair = new Pair(1,2,"A","A",10,20,1);
var path = new TestPath(.05m,true,true,true,false);
var source = new Supply(50,0,null,null);
Grant Request(TestPath? p=null, Supply? s=null, decimal demand=45, decimal input=50, decimal receiver=45) =>
    model.Request(pair,p??path,s??source,1,demand,input,receiver,limits.DefaultSourceBatteryReserveFraction);
Equal(50,Request().RequestMW,"maximum input");
Equal(5,Request(demand:5).RequestMW*model.Efficiency(.05m,false),"demand cap");
Equal(2,Request(receiver:2).RequestMW*model.Efficiency(.05m,false),"receiver cap");
Equal(3,Request(input:3).RequestMW,"input cap");
Equal(0,Request(s:new(0,0,null,null)).RequestMW,"no source");
Equal(2,Request(s:new(50,48,null,null)).RequestMW,"local priority");
Equal(0,Request(s:new(50,0,20,100)).RequestMW,"at reserve");
Equal(1,Request(s:new(50,2,23,100)).RequestMW,"reserve crossing includes local load");
Equal(0,Request(p:path with{Km=.101m}).RequestMW,"short mode only");
Equal(0,Request(p:path with{ShortClearPathConfirmed=false}).RequestMW,"unconfirmed path");
Equal(0,Request(p:path with{BothWorking=false}).RequestMW,"disabled endpoint");
Equal(0,Request(p:path with{Authorized=false}).RequestMW,"unauthorized");
foreach(var pairs in new Pair[][]{[],[pair,pair],[pair,new(2,1,"B","B",20,10,1)],[pair,new(1,3,"C","C",10,30,1)],
    [pair,new(3,2,"D","D",30,20,1)],[pair with{RxGrid=1}],[pair with{RxTag="other"}]})
    Equal(0,Allocation.Select(pairs)==null?0:1,"reject invalid topology");
Equal(1,Allocation.Select([pair])==pair?1:0,"explicit pair");
var ledger=new Settlement();
Equal(0,ledger.BudgetMJ(1,Request(),1,new(pair,1,0),45,45,pair),"requested but unpaid");
Equal(10*Request().Efficiency,ledger.BudgetMJ(2,Request(),1,new(pair,2,10),45,45,pair),"partial actual draw");
Equal(0,ledger.BudgetMJ(2,Request(),1,new(pair,2,10),45,45,pair),"duplicate");
Equal(0,ledger.BudgetMJ(3,Request(),1,new(pair,3,10),45,45,null),"disconnect");
Equal(0,ledger.BudgetMJ(3,Request(),1,new(pair,3,10),45,45,pair),"stale reconnect");
Equal(2,ledger.BudgetMJ(4,Request(),1,new(pair,4,50),2,45,pair),"demand changed");
Equal(1,ledger.BudgetMJ(5,Request(),1,new(pair,5,50),45,1,pair),"cap changed");
Equal(5*Request().Efficiency,ledger.BudgetMJ(6,Request(),.1m,new(pair,6,50),45,45,pair),"bounded interval");
Equal(0,ledger.BudgetMJ(7,Request(),1,new(pair,7,10),45,45,pair with {Generation=2}),"reconnect epoch");
Equal(0,ledger.BudgetMJ(8,Request(),1,new(pair with {RxBlock=22},8,10),45,45,pair),"wrong endpoint debit");
Equal(0,ledger.BudgetMJ(9,Request(),1,new(pair,8,10),45,45,pair),"wrong interval debit");
Equal(0,new Allocation(limits with {MaxRangeKm=0}).Efficiency(0,false),"invalid range data");
Console.WriteLine($"{count} allocation assertions passed.");