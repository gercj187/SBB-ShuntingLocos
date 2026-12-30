//FILE:		PhysxBrake.cs

using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using DV.Simulation.Brake;
using HarmonyLib;

namespace De2_922
{
	/// <summary>
	/// PhysxSimulationRework ersetzt das Bremsmodell des Spiels: Jede Lok hat dort ein Führerbremsventil, das die Leitung in jedem Schritt auf
	/// seinen eigenen Druck stellt. Eingriffe in die Leitung müssen deshalb über dieses Ventil gehen. Die Mod ist keine Voraussetzung;
	/// ihre Typen werden einmal aufgelöst und die Zugriffe übersetzt.
	/// </summary>
	internal static class PhysxBrake
	{
		private const string Space = "PhysxSimulationRework.BrakeModel.";
		/// <summary>Auftrag "Leitung leeren", sonst Überdruck über 5 bar.</summary>
		public const float Vent = -1f;

		/// <summary>Ventile, die gerade die WE2-922 stellt.</summary>
		public static readonly Dictionary<object, float> Orders = new();

		private static bool looked;
		private static Func<BrakeSystem, object?>? valveOf;
		private static Action<BrakeSystem, double>? limit;
		private static Action<object>? empty;
		private static Action<object, double>? overcharge;

		/// <summary>Ventil der Lok, wenn die andere Mod sie gerade rechnet. Hält zugleich deren Rechnung wach.</summary>
		public static object? Valve(BrakeSystem brakes)
		{
			if (!looked)
				Look();
			return valveOf?.Invoke(brakes);
		}

		/// <summary>Steuerbehälter eines Fahrzeugs begrenzen, bar mit Luftdruck.</summary>
		public static void Limit(BrakeSystem brakes, float level) => limit?.Invoke(brakes, level * 1e5);

		private static void Look()
		{
			looked = true;
			var sets = AccessTools.TypeByName(Space + "Sim.BrakeSets");
			if (sets == null)
				return;
			try
			{
				var air = AccessTools.TypeByName(Space + "Sim.CarAir");
				var valve = AccessTools.TypeByName(Space + "Core.DriverBrakeValve");
				var handles = AccessTools.Method(sets, "Handles", new[] { typeof(BrakeSystem) });
				var tryGet = AccessTools.Method(sets, "TryGet");
				var system = Expression.Parameter(typeof(BrakeSystem));
				var car = Expression.Variable(air);
				var none = Expression.Constant(null, typeof(object));
				var brake = Expression.Property(car, "Brake");
				var engine = Expression.Property(brake, "Locomotive");
				var nothing = Expression.Constant(null);

				valveOf = Expression.Lambda<Func<BrakeSystem, object?>>(Expression.Block(new[] { car },
					Expression.Condition(
						Expression.AndAlso(Expression.Call(handles, system), Expression.AndAlso(Expression.Call(tryGet, system, car), Expression.NotEqual(engine, nothing))),
						Expression.Block(Expression.Call(car, "Touch", null), Expression.Convert(Expression.Property(engine, "DriverValve"), typeof(object))),
						none)), system).Compile();

				// Steuerbehälter des Wagens, der Lok und der im Spiel nachgebildete der Lokbremse
				var level = Expression.Parameter(typeof(double));
				var own = Expression.Property(brake, "Distributor");
				var pilot = Expression.Property(engine, "Distributor");
				var copy = Expression.Field(car, "psrLocoControl");
				var bar = Expression.Convert(Expression.Divide(level, Expression.Constant(1e5)), typeof(float));
				limit = Expression.Lambda<Action<BrakeSystem, double>>(Expression.Block(new[] { car },
					Expression.IfThen(Expression.Call(tryGet, system, car), Expression.Block(
						Expression.IfThen(Expression.NotEqual(own, nothing), Lower(own)),
						Expression.IfThen(Expression.NotEqual(engine, nothing), Expression.Block(Lower(pilot),
							Expression.IfThen(Expression.GreaterThan(copy, bar), Expression.Assign(copy, bar))))))), system, level).Compile();

				var item = Expression.Parameter(typeof(object));
				var typed = Expression.Convert(item, valve);
				var position = Expression.Property(typed, "Position");
				empty = Expression.Lambda<Action<object>>(Expression.Block(
					Expression.Assign(position, Expression.Constant(Enum.Parse(position.Type, "Emergency"), position.Type)),
					Expression.Assign(Expression.Property(typed, "CutIn"), Expression.Constant(true))), item).Compile();
				overcharge = Expression.Lambda<Action<object, double>>(Expression.Call(typed, "RestoreOvercharge", null, level), item, level).Compile();

				new Harmony(Main.Mod.Info.Id + ".PhysxBrake").Patch(AccessTools.Method(valve, "Step"),
					prefix: new HarmonyMethod(typeof(PhysxBrake).GetMethod(nameof(BeforeStep), BindingFlags.Static | BindingFlags.NonPublic)));
				ModLog.Info("Bremsmodell von PhysxSimulationRework angebunden");

				Expression Lower(Expression distributor)
				{
					var pressure = Expression.Property(Expression.Property(distributor, "ControlReservoir"), "Pressure");
					return Expression.IfThen(Expression.GreaterThan(pressure, level), Expression.Assign(pressure, level));
				}
			}
			catch (Exception e)
			{
				valveOf = null;
				limit = null;
				ModLog.Error("Bremsmodell von PhysxSimulationRework passt nicht, Angleichen und Funkbremse ohne Wirkung", e);
			}
		}

		private static void BeforeStep(object __instance)
		{
			if (Orders.Count == 0 || !Orders.TryGetValue(__instance, out float order))
				return;
			if (order < 0f)
				empty!(__instance);
			else
				overcharge!(__instance, order * 1e5);
		}
	}
}
