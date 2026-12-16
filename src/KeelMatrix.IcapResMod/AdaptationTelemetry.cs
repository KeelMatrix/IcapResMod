using KeelMatrix.Telemetry;

namespace KeelMatrix.IcapResMod;

internal static class AdaptationTelemetry
{
    private static readonly Lazy<Client> Shared = new(() => new Client("icapresmod", typeof(IcapResModClient)));

    internal static void Completed()
    {
        Client client = Shared.Value;
        client.TrackActivation();
        client.TrackHeartbeat();
    }
}
