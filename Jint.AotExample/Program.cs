using Jint;

var engine = new Engine(cfg => cfg
    .AllowClr()
    .UseLocalization()
);

engine.SetValue("company", new Company());

Console.WriteLine($"Company's name: {engine.Evaluate("company.name")}");
Console.WriteLine($"Company's field: {engine.Evaluate("company.field")}");
Console.WriteLine($"Company's indexer: {engine.Evaluate("company[42]")}");
Console.WriteLine($"Company's greeting: {engine.Evaluate("company.sayHello('Mary')")}");

// The texts of the other languages and the time zones are resources that Jint.Localization and NodaTime read by name.
Console.WriteLine($"German date: {engine.Evaluate("new Date(0).toLocaleDateString('de', { dateStyle: 'long', timeZone: 'UTC' })")}");
Console.WriteLine($"Dublin's offset in 1900: {engine.Evaluate("Temporal.Instant.from('1900-01-01T00:00Z').toZonedDateTimeISO('Europe/Dublin').offset")}");


public class Company
{
    public string Field = "public field value";
    public string Name => "Jint";
    public string SayHello(string name) => $"Hello {name}!";
    public int this[int index] => index;
}

