using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
class Program
{
    static void Main(string[] args)
    {
        if (args.Length != 1 || Environment.GetEnvironmentVariable("HBS_HTTP_LOAD_TEST") != "1")
            throw new InvalidOperationException("Start this host only from the isolated HTTP load runner.");
        var bin = Path.GetFullPath(args[0]);
        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            var path = Path.Combine(bin, name.Name + ".dll");
            return File.Exists(path) ? ctx.LoadFromAssemblyPath(path) : null;
        };
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(bin, "HBS.dll"));
        var config = assembly.GetType("UCS.Helpers.ConfigurationManager");
        config.GetMethod("Initialize").Invoke(null, null);
        var settings = (Dictionary<string, string>)config.GetField("AppSettings").GetValue(null);
        if (settings["APIHost"] != "127.0.0.1"
            || settings["MongoDatabaseName"] != "hbs_test_http_isolated"
            || !Uri.TryCreate(settings["MongoConnectionString"], UriKind.Absolute, out Uri mongo)
            || mongo.Host != "127.0.0.1")
            throw new InvalidOperationException("The benchmark host refuses non-isolated listeners or databases.");
        assembly.GetType("UCS.Database.GameStateStore").GetMethod("Initialize").Invoke(null, null);
        Activator.CreateInstance(assembly.GetType("UCS.WebAPI.API"), true);
        Console.WriteLine("HTTP_LOAD_HOST_STARTING");
        Thread.Sleep(Timeout.Infinite);
    }
}
