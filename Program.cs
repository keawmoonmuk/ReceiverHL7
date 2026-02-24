using Microsoft.AspNetCore.Mvc;
using Swashbuckle.AspNetCore.SwaggerGen;

var builder = WebApplication.CreateBuilder(args);

// Add services
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSingleton<Services.HL7ForwarderService>();
// Inject IConfiguration ให้กับ HL7ReceiverService
builder.Services.AddSingleton<Services.HL7ReceiverService>(sp =>
    new Services.HL7ReceiverService(
        sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Services.HL7ReceiverService>>(),
        sp.GetRequiredService<Services.HL7ForwarderService>(),
        sp.GetRequiredService<IConfiguration>()
    )
);

var app = builder.Build();

// Configure the HTTP request pipeline
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseRouting();
app.MapControllers();

// Start HL7 TCP Listener
var hl7Service = app.Services.GetRequiredService<Services.HL7ReceiverService>();
_ = Task.Run(() => hl7Service.StartListening());

app.Run();