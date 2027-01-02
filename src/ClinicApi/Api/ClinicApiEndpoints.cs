using ClinicApi.Assistant;
using ClinicApi.Bookings;
using ClinicApi.Catalog;
using ClinicApi.Patients;
using ClinicApi.Payments;
using ClinicApi.Security;
using ClinicApi.Slots;
using ClinicApi.Waitlist;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace ClinicApi.Api;

public static class ClinicApiEndpoints
{
    public static IEndpointRouteBuilder MapClinicApi(this IEndpointRouteBuilder app)
    {
        var v1 = app.MapGroup("/v1");
        v1.MapAuthEndpoints();
        v1.MapAccountEndpoints();
        v1.MapStaffInvitationEndpoints();
        v1.MapStaffAccountEndpoints();
        v1.MapCatalogEndpoints();
        v1.MapSlotEndpoints();
        v1.MapBookingEndpoints();
        v1.MapPaymentEndpoints();
        v1.MapWaitlistEndpoints();
        v1.MapPatientEndpoints();
        v1.MapAssistantEndpoints();
        return app;
    }
}
