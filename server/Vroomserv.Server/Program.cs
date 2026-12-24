using Vroomserv.Server;

var app = App.Build(args);
await App.InitializeAsync(app);
await app.RunAsync();
