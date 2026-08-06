var builder = WebApplication.CreateBuilder(args);

// Set a fixed port for the Electron app to connect to
builder.WebHost.UseUrls("http://localhost:5158");

var app = builder.Build();

// Serve the React frontend from wwwroot
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/hello", () => "Hello from Hell Backend!");

app.Run();
