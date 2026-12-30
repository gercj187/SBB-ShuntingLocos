//FILE:		CabLevers.cs

using System;
using System.Collections.Generic;
using System.Linq;
using DV.CabControls;
using DV.Simulation.Controllers;
using DV.Simulation.Ports;
using HarmonyLib;
using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Bremshebel der WE2-922 im Funkmodus (Schlüssel gedreht): Sie bleiben stehen, wenn das Funkgerät die Lok bedient, wirken aber immer.
	/// Danach nehmen sie wieder die Stellung der Lok an. Den Kombihebel trennt CabMaster ab.
	/// </summary>
	internal sealed class CabLevers : MonoBehaviour
	{
		private const float Least = 0.02f;		// kleinere Bewegungen sind nur Erschütterungen

		private sealed class Lever
		{
			public readonly ControlImplBase Control;
			public readonly Port Port;
			public readonly Action<float> Follow;			// Lok -> Hebel (vom Spiel)
			public readonly Action<ValueChangedEventArgs> Send;	// Hebel -> Lok (vom Spiel)
			public readonly Action<ValueChangedEventArgs> Brake;	// Hebel -> Lok im Funkmodus
			private float rest;

			public Lever(InteractablePortFeeder feeder, ControlImplBase control, Port port)
			{
				Control = control;
				Port = port;
				Follow = AccessTools.MethodDelegate<Action<float>>(AccessTools.Method(typeof(InteractablePortFeeder), "PropagateSimValue"), feeder);
				Send = AccessTools.MethodDelegate<Action<ValueChangedEventArgs>>(AccessTools.Method(typeof(InteractablePortFeeder), "OnControlChanged"), feeder);
				Brake = Pull;
			}

			public void Free()
			{
				Port.ValueUpdatedInternally -= Follow;
				Control.ValueChanged -= Send;
				rest = Control.Value;
				Control.ValueChanged += Brake;
			}

			public void Couple()
			{
				Control.ValueChanged -= Brake;
				Control.SetValue(Port.Value);
				Port.ValueUpdatedInternally += Follow;
				Control.ValueChanged += Send;
			}

			public void Drop()
			{
				if (Control != null)
					Control.ValueChanged -= Brake;
			}

			private void Pull(ValueChangedEventArgs e)
			{
				if (Mathf.Abs(e.newValue - rest) < Least)
					return;
				// Anlegen löst nie eine stärkere Bremsung des Funkgeräts
				Port.ExternalValueUpdate(e.newValue > rest ? Mathf.Max(Port.Value, e.newValue) : e.newValue);
				rest = e.newValue;
			}
		}

		private readonly List<Lever> levers = new();
		private InteractablePortFeedersController? feeders;
		private CabExtras? extras;
		private SimulationFlow? flow;
		private bool ready, free;

		private void Update()
		{
			if (!ready && !Connect())
				return;
			bool radio = extras != null && extras.Radio.InUse;
			if (radio == free)
				return;
			free = radio;
			foreach (var lever in levers)
			{
				if (radio)
					lever.Free();
				else
					lever.Couple();
			}
		}

		/// <summary>Erst wenn das Spiel die Hebel angeschlossen hat (einige Bilder nach dem Laden).</summary>
		private bool Connect()
		{
			var car = TrainCar.Resolve(gameObject);
			flow = car != null && car.SimController != null ? car.SimController.SimulationFlow : null;
			if (flow == null)
				return false;
			feeders ??= GetComponent<InteractablePortFeedersController>();
			var mine = feeders.entries.Where(f => f != null && f.portId is "brake.EXT_IN" or "indBrake.EXT_IN").ToArray();
			if (feeders.IsCurrentlySettingInitialValues || mine.Any(f => f.GetComponent<ControlImplBase>() == null) || Time.time < started + 0.5f)
				return false;
			extras = car!.GetComponent<CabExtras>();
			foreach (var f in mine)
				if (flow.TryGetPort(f.portId, out var port))
					levers.Add(new Lever(f, f.GetComponent<ControlImplBase>(), port));
			return ready = true;
		}

		private float started;

		private void Start() => started = Time.time;

		private void OnDestroy()
		{
			if (free)
				foreach (var lever in levers)
					lever.Drop();
		}
	}
}
