using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class CatalogApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public CatalogApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Discovery_ReturnsDoctorsAndServicesWithoutAuth()
    {
        var catalog = await SeedCatalogAsync();
        var client = _factory.CreateClient();

        var doctorsResponse = await client.GetAsync("/v1/doctors");
        var servicesResponse = await client.GetAsync("/v1/services");

        Assert.Equal(HttpStatusCode.OK, doctorsResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, servicesResponse.StatusCode);
        var doctors = await doctorsResponse.Content.ReadFromJsonAsync<JsonElement>();
        var services = await servicesResponse.Content.ReadFromJsonAsync<JsonElement>();
        var doctor = doctors.EnumerateArray()
            .Single(entry => entry.GetProperty("id").GetGuid() == catalog.DoctorId);
        Assert.Equal("Dr Catalog", doctor.GetProperty("fullName").GetString());
        Assert.Equal("Family Medicine", doctor.GetProperty("specialty").GetString());
        Assert.Equal("Catalog bio", doctor.GetProperty("bio").GetString());
        Assert.Equal("/doctors/dr-catalog.jpg", doctor.GetProperty("photoUrl").GetString());
        var service = services.EnumerateArray()
            .Single(entry => entry.GetProperty("id").GetGuid() == catalog.ServiceId);
        Assert.Equal("Catalog Consultation", service.GetProperty("name").GetString());
        Assert.Equal(30, service.GetProperty("durationMinutes").GetInt32());
    }

    private async Task<CatalogSeeded> SeedCatalogAsync()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        var serviceId = ClinicId.New();
        db.Doctors.Add(new Doctor(doctorId, "Dr Catalog")
        {
            Specialty = "Family Medicine",
            Bio = "Catalog bio",
            PhotoUrl = "/doctors/dr-catalog.jpg",
        });
        db.Services.Add(new Service(serviceId, "Catalog Consultation", 30));
        await db.SaveChangesAsync();
        return new CatalogSeeded(doctorId, serviceId);
    }

    private sealed record CatalogSeeded(Guid DoctorId, Guid ServiceId);
}
