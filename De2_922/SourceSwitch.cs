//FILE:		SourceSwitch.cs

using System.Linq;
using DV.CabControls;
using DV.CabControls.Spec;
using DV.HUD;
using DV.KeyboardInput;
using DV.Simulation.Ports;
using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Sicherungsschalter mit drei Stellungen an WE2-921 und WE2-922 (Vorgabe): oben Batterie, Mitte aus, unten Stromabnehmer.
	/// Dahinter stehen zwei Sicherungen der Simulation, die sich gegenseitig ausschließen (siehe Pantograph); Speichern und
	/// Multiplayer macht dadurch das Spiel. Aussehen wie die anderen Sicherungen, Mechanik vom Fahrtrichtungshebel der DE2.
	/// </summary>
	internal sealed class SourceSwitch : MonoBehaviour
	{
		public const string Group = "BreakerSource", Label = "BreakerBattery";
		private const string Control = "C_BreakerSource";
		private const float Down = -52f, Up = 32f;		// wie die Sicherungen der DE2

		private ControlImplBase? control;
		private SimulationFlow? flow;
		private Fuse? pantograph, battery;
		private bool writing;
		private const float Settle = 0.6f;		// so lange pendelt der Griff nach dem Laden in seine Raste
		private float ready = -1f;

		/// <summary>Ersetzt die Sicherung des Stromabnehmers. Die alte bleibt unsichtbar für die Bildschirm-Anzeige.</summary>
		public static void Build(Transform cab)
		{
			Transform right = cab.Find("RightCluster"), old = right.Find("BreakerStarter");
			var look = old.GetComponentInChildren<MeshRenderer>(true);
			var group = new GameObject(Group) { layer = old.gameObject.layer }.transform;
			group.SetParent(right, false);
			group.localPosition = old.localPosition;
			group.localRotation = old.localRotation;

			var lever = Instantiate(cab.Find("DashCluster/Reverser/C_Reverser").gameObject, group, false).transform;
			lever.name = Control;
			lever.localPosition = Vector3.zero;
			lever.localRotation = Quaternion.identity;
			foreach (var input in lever.GetComponentsInChildren<AKeyboardInput>(true))
				DestroyImmediate(input);
			DestroyImmediate(lever.GetComponent<InteractablePortFeeder>());

			var spec = lever.GetComponent<Lever>();
			spec.jointAxis = Vector3.down;
			spec.jointLimitMin = Down;
			spec.jointLimitMax = Up;
			spec.notches = 3;
			spec.invertDirection = false;
			spec.scrollWheelHoverScroll = 1f;
			// Greifzone wie an der alten Sicherung
			var area = Instantiate(old.Find("IA_BreakerStarter").gameObject, group, false);
			area.name = "IA_BreakerSource";
			spec.nonVrStaticInteractionArea = area.GetComponent<DV.Interaction.StaticInteractionArea>();
			var model = lever.GetComponentInChildren<MeshRenderer>(true);
			model.transform.localPosition = look.transform.localPosition;
			model.transform.localRotation = look.transform.localRotation;
			model.transform.localScale = look.transform.localScale;
			model.GetComponent<MeshFilter>().sharedMesh = look.GetComponent<MeshFilter>().sharedMesh;
			model.sharedMaterials = look.sharedMaterials;
			var grip = spec.colliderGameObjects[0].GetComponent<CapsuleCollider>();
			grip.transform.localPosition = new Vector3(0f, 0f, 0.014f);
			grip.transform.localRotation = Quaternion.identity;
			grip.radius = 0.014f;
			grip.height = 0.036f;
			if (spec.interactionPoint != null)
				spec.interactionPoint.localPosition = new Vector3(0f, 0f, 0.022f);
			(lever.GetComponent<NotchedControlCustomNames>() ?? lever.gameObject.AddComponent<NotchedControlCustomNames>()).customNames = new[] { "", "0", "" };
			lever.gameObject.AddComponent<SourceSwitch>();

			foreach (var r in old.GetComponentsInChildren<Renderer>(true))
				r.enabled = false;
			NewCab.Bury(old);

			// Schild "Batterie" über dem Schalter auf dem oberen Rand des Kastens, "Stromabnehmer" steht schon darunter
			var below = cab.Find("Labels").Cast<Transform>().First(l => l.name == "Starter" && l.localPosition.y < 2.4f);
			var above = Instantiate(below.gameObject, below.parent, false).transform;
			above.name = Label;
			above.localPosition = new Vector3(below.localPosition.x, 2.4257f, below.localPosition.z);
			above.GetComponentInChildren<DV.Localization.Localize>(true).key = Names.BatteryKey;
		}

		private void OnEnable()
		{
			Loc.LanguageChanged += Name;
			Name();
		}

		private void OnDisable() => Loc.LanguageChanged -= Name;

		private void OnDestroy() => Release();

		private void Name() => GetComponent<NotchedControlCustomNames>().customNames = new[] { Loc.T("cab.pantograph"), "0", Loc.T("cab.battery") };

		private void Update()
		{
			// das Spiel baut den Griff erst nach dem Laden, und die Simulation kann mit der Lok wechseln
			if (control == null)
			{
				control = GetComponent<ControlImplBase>();
				if (control == null)
					return;
				control.ValueChanged += Moved;
			}
			// Vor und während des ersten Einrastens meldet der Griff falsche Stellungen, damit fielen beim Betreten beide Sicherungen
			if (ready < 0f)
			{
				if (GetComponent<HingeJoint>() == null)
					return;
				ready = Time.time + Settle;
			}
			if (Time.time < ready && flow != null)
				Show(true);
			var car = TrainCar.Resolve(gameObject);
			var sim = car != null && car.SimController != null ? car.SimController.SimulationFlow : null;
			if (sim == flow)
				return;
			Release();
			flow = sim;
			if (flow == null || !flow.TryGetFuse("fusebox.ENGINE_STARTER", out pantograph) || !flow.TryGetFuse(ElectricCab.BatteryFuse, out battery))
				return;
			pantograph.StateUpdated += Show;
			battery.StateUpdated += Show;
			Show(true);
		}

		private void Release()
		{
			if (pantograph != null)
				pantograph.StateUpdated -= Show;
			if (battery != null)
				battery.StateUpdated -= Show;
			pantograph = battery = null;
		}

		private void Moved(ValueChangedEventArgs e)
		{
			if (writing || pantograph == null || battery == null || ready < 0f || Time.time < ready)
				return;
			writing = true;
			// erst aus, dann ein: Beide zugleich gibt es nicht
			bool line = e.newValue < 0.25f, cell = e.newValue > 0.75f;
			if (!line)
				pantograph.ChangeState(false);
			if (!cell)
				battery.ChangeState(false);
			if (line)
				pantograph.ChangeState(true);
			if (cell)
				battery.ChangeState(true);
			writing = false;
		}

		private void Show(bool _)
		{
			if (writing || control == null || battery == null || pantograph == null)
				return;
			float value = battery.State ? 1f : pantograph.State ? 0f : 0.5f;
			if (Mathf.Abs(control.Value - value) < 0.01f)
				return;
			writing = true;
			control.SetValue(value);
			writing = false;
		}
	}
}
