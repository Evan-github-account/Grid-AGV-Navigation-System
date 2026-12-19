using System.Text.Json.Serialization;

namespace AgvVcs.Core;

/// <summary>System parameters (original SystemParameter.cs). Times are in simulated seconds; JSON names match the Python build.</summary>
public class Params
{
    [JsonPropertyName("tick_seconds")] public double TickSeconds { get; set; } = 0.5;
    [JsonPropertyName("min_energy")] public double MinEnergy { get; set; } = 40;
    [JsonPropertyName("idle_energy")] public double IdleEnergy { get; set; } = 60;
    [JsonPropertyName("work_energy")] public double WorkEnergy { get; set; } = 70;
    [JsonPropertyName("max_energy")] public double MaxEnergy { get; set; } = 98;
    [JsonPropertyName("drain_per_move")] public double DrainPerMove { get; set; } = 0.35;
    [JsonPropertyName("drain_per_second")] public double DrainPerSecond { get; set; } = 0.02;
    [JsonPropertyName("charge_per_second")] public double ChargePerSecond { get; set; } = 2.0;
    [JsonPropertyName("max_path")] public int MaxPath { get; set; } = 6;
    [JsonPropertyName("max_path_forecast")] public int MaxPathForecast { get; set; } = 15;
    [JsonPropertyName("max_agv_in_station")] public int MaxAgvInStation { get; set; } = 1;
    [JsonPropertyName("re_route_min")] public double ReRouteMin { get; set; } = 2.0;
    [JsonPropertyName("re_route_max")] public double ReRouteMax { get; set; } = 5.0;
    [JsonPropertyName("max_speed")] public int MaxSpeed { get; set; } = 40;
    [JsonPropertyName("turn_spend")] public int TurnSpend { get; set; } = 5;
    /// <summary>Ticks needed for a 90 deg in-place turn (1 tick = TickSeconds).</summary>
    [JsonPropertyName("turn_ticks")] public int TurnTicks { get; set; } = 1;
    /// <summary>Lift / drop time: simulated AGVs take this long; it is also the estimate shown while lifting.</summary>
    [JsonPropertyName("lift_seconds")] public double LiftSeconds { get; set; } = 1.0;
    [JsonPropertyName("normal_spend")] public int NormalSpend { get; set; } = 1;
    [JsonPropertyName("g_weight")] public int GWeight { get; set; } = 50;
    [JsonPropertyName("h_weight")] public int HWeight { get; set; } = 1;
    [JsonPropertyName("no_pass_through_rack")] public bool NoPassThroughRack { get; set; } = true;
    [JsonPropertyName("auto_charge_period")] public double AutoChargePeriod { get; set; } = 10.0;
    [JsonPropertyName("idle_charge_after")] public double IdleChargeAfter { get; set; } = 60.0;
    [JsonPropertyName("auto_park")] public bool AutoPark { get; set; } = true;
    [JsonPropertyName("auto_park_after")] public double AutoParkAfter { get; set; } = 3.0;
    [JsonPropertyName("auto_tasks")] public bool AutoTasks { get; set; } = false;
    [JsonPropertyName("auto_task_period")] public double AutoTaskPeriod { get; set; } = 4.0;
}
