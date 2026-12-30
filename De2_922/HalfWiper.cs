//FILE:		HalfWiper.cs

using System;
using System.Collections.Generic;
using DV.Rain;
using HarmonyLib;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Schnelle Wischerstufe ohne Streifen außerhalb des Wischfelds. Der Wisch-Shader des Spiels räumt je Rechenschritt die Fläche zwischen letzter
	/// und jetziger Lage des Blatts. Dreht es sich dabei weiter als etwa 2,5°, räumt er quer dazu noch ein schmales Band über die ganze Scheibe.
	/// Bei schneller Drehung wischt deshalb ein zweites, unsichtbares Blatt die erste Hälfte des Schritts und das echte nur die zweite.
	/// </summary>
	internal sealed class HalfWiper : MonoBehaviour
	{
		private const float Split = 2f;				// Grad je Rechenschritt; halbe Schritte unter 0,8° übergeht der Shader

		private static readonly Dictionary<Window, HalfWiper> all = new();
		private static readonly Func<Window, Matrix4x4> matrix = AccessTools.MethodDelegate<Func<Window, Matrix4x4>>(AccessTools.Method(typeof(Window), "GetWindowMatrix"));

		public Window window = null!;
		public Wiper blade = null!, half = null!;
		public Transform driver = null!;

		private Vector3 start, end;				// letzte Lage, gemessen am Antrieb
		private bool known;

		/// <summary>Am Prefab: dem Blatt sein zweites geben. Es muss in der Liste davor stehen, damit es die Tropfen zuerst schiebt.</summary>
		public static void Add(Window window, Wiper blade, Transform driver)
		{
			var go = new GameObject("De2_922_HalfWiper");
			go.SetActive(false);
			go.transform.SetParent(driver, false);
			var half = go.AddComponent<Wiper>();
			half.start = Point("Start");
			half.end = Point("End");
			var own = go.AddComponent<HalfWiper>();
			own.window = window;
			own.blade = blade;
			own.half = half;
			own.driver = driver;
			var list = new List<Wiper>(window.wipers);
			list.Insert(list.IndexOf(blade), half);
			window.wipers = list.ToArray();
			go.SetActive(true);

			Transform Point(string name)
			{
				var t = new GameObject(name).transform;
				t.SetParent(go.transform, false);
				return t;
			}
		}

		private void OnEnable()
		{
			all[window] = this;
			known = false;
		}

		private void OnDisable() => all.Remove(window);

		private void Step()
		{
			half.driver = blade.driver;
			half.disableCollision = blade.disableCollision;
			Vector3 a = driver.InverseTransformPoint(blade.start.position), b = driver.InverseTransformPoint(blade.end.position);
			bool fast = known && Vector3.Angle(b - a, end - start) > Split;
			half.start.position = driver.TransformPoint(fast ? (a + start) / 2f : a);
			half.end.position = driver.TransformPoint(fast ? (b + end) / 2f : b);
			start = a;
			end = b;
			known = true;

			var toWindow = matrix(window).inverse;
			Vector3 middleStart = toWindow.MultiplyPoint3x4(half.start.position), middleEnd = toWindow.MultiplyPoint3x4(half.end.position);
			middleStart.z = middleEnd.z = 0f;
			if (fast)
			{
				half.lastStart = blade.lastStart;
				half.lastEnd = blade.lastEnd;
				blade.lastStart = middleStart;
				blade.lastEnd = middleEnd;
			}
			else
			{
				half.lastStart = middleStart;			// ohne Bewegung wischt es nichts
				half.lastEnd = middleEnd;
			}
		}

		[HarmonyPatch(typeof(Window), nameof(Window.Simulate))]
		private static class SimulatePatch
		{
			private static void Prefix(Window __instance)
			{
				if (all.Count > 0 && all.TryGetValue(__instance, out var own))
					own.Step();
			}
		}
	}
}
