using Godot;

/// <summary>
/// Startup validation for the tuning invariants that dotnet build cannot see. Runs from
/// MatchManager._Ready and prints to the Godot console as "RegressionChecks:" lines, following
/// the same pattern as ContentValidator in the sibling project.
///
/// The calibration table it prints is the point of the file. Knockback numbers are meaningless
/// in the abstract - what matters is "does this move kill at a sensible percent", and that can
/// only be judged against the stage's actual dimensions.
/// </summary>
public static class RegressionChecks
{
	public static void RunAll()
	{
		CheckKnockbackIsMonotonic();
		CheckWeightReducesKnockback();
		CheckMovesetsAreComplete();
		CheckEveryUpSpecialRecovers();
		CheckWeightSpeedRule();
		CheckNoMoveIsAlwaysCorrect();
		CheckSounds();
		CheckWeakerIsFaster();
		CheckStories();
		CheckSharedSavesAreInert();
		PrintCalibrationTable();
	}

	/// <summary>
	/// A save shared online is rebuilt from plain values (SaveFiles.Clean): a doctored one naming a
	/// Godot object or a script keeps none of it, and an honest one comes through whole.
	/// </summary>
	static void CheckSharedSavesAreInert()
	{
		string honest = "[unlocked]\n\ncircy=true\n\n[sets]\n\nstages=\"2,0,1\"\n\n[circy]\n\nat=3\n";
		string doctored = honest + "\n[evil]\n\nx=Object(RefCounted,\"script\":Object(GDScript,\"script/source\":\"extends RefCounted\"))\n"
			+ "y=Resource(\"res://icon.png\")\n\n[circy]\n\nz=\"a\\\"b\"\n";
		string cleaned = SaveFiles.Clean(doctored);
		var config = new ConfigFile();
		config.Parse(cleaned);
		bool kept = (bool)config.GetValue("unlocked", "circy", false) && (string)config.GetValue("sets", "stages", "") == "2,0,1"
			&& (int)config.GetValue("circy", "at", 0) == 3;
		bool inert = !cleaned.Contains("Object(") && !cleaned.Contains("Resource(") && !config.HasSection("evil")
			&& !config.HasSectionKey("circy", "z");
		if (!kept || !inert) GD.PushError($"RegressionChecks: a shared save was not cleaned:\n{cleaned}");
		GD.Print($"RegressionChecks: shared saves - {(kept && inert ? "doctored values dropped, honest ones kept" : "NOT CLEAN")}");
	}

	/// <summary>
	/// Every story.txt read and checked: a misspelt fighter, face, item or sound fails here, at
	/// startup, rather than as a line silently skipped in the middle of someone's story.
	/// </summary>
	static void CheckStories()
	{
		var problems = StoryScript.Check();
		foreach (string problem in problems) GD.PushError($"RegressionChecks: story {problem}");
		GD.Print($"RegressionChecks: stories - {(problems.Count == 0 ? "all scripts read cleanly" : $"{problems.Count} problem(s)")}");
	}

	/// <summary>The moves that are swung over and over, for the speed check: everything but the specials.</summary>
	static readonly MoveSlot[] SpammedSlots =
	{
		MoveSlot.Jab, MoveSlot.ForwardTilt, MoveSlot.UpTilt, MoveSlot.DownTilt, MoveSlot.DashAttack,
		MoveSlot.NeutralAir, MoveSlot.ForwardAir, MoveSlot.BackAir, MoveSlot.UpAir, MoveSlot.DownAir,
		MoveSlot.ForwardSmash, MoveSlot.UpSmash, MoveSlot.DownSmash,
	};

	/// <summary>
	/// All the damage a move does if every hit lands: a multi-hit's link hits count, and so does
	/// every follow-up in a combo string (ComboNext), since the string is what the move is for.
	/// </summary>
	public static float TotalDamage(MoveData move)
	{
		float total = 0.0f;
		for (MoveData m = move; m != null; m = m.ComboNext)
		{
			total += m.Damage;
			if (m.RehitFrames > 0 && m.LinkHit != null)
			{
				int hits = Mathf.CeilToInt(m.ActiveFrames / (float)m.RehitFrames);
				total += (hits - 1) * m.LinkHit.Damage;
			}
		}
		return total;
	}

	/// <summary>
	/// How long a move takes to throw again: its whole length, or for a combo string, every link
	/// up to the end of its hit and then the last link's endlag - the follow-up comes out as soon
	/// as each hit is done (see Fighter.TickAttacking).
	/// </summary>
	public static int TotalFrames(MoveData move)
	{
		int total = 0;
		for (MoveData m = move; m != null; m = m.ComboNext)
		{
			total += m.StartupFrames + m.ActiveFrames;
			if (m.ComboNext == null) total += m.EndlagFrames;
		}
		return total;
	}

	/// <summary>
	/// A weaker move must be quicker to throw out again than a stronger one, within each fighter -
	/// otherwise there is no reason to use it, and every fighter's moves blur into one speed. Each
	/// move is measured by its whole length, startup to the last frame of endlag, since that is how
	/// often it can be thrown. A pair is reported when one does clearly less damage (2 or more) yet
	/// takes clearly longer (3 frames or more). Then the move list, slowest first, for reading.
	/// </summary>
	static void CheckWeakerIsFaster()
	{
		for (int i = 0; i < FighterCatalog.Count; i++)
		{
			FighterData fighter = FighterCatalog.Get(i);
			var moves = new System.Collections.Generic.List<MoveData>();
			foreach (MoveSlot slot in SpammedSlots)
			{
				MoveData move = fighter.Move(slot);
				// A summon - the MiniBot - hits long after he has recovered from setting it down, so
				// its length says nothing about how often it lands. One-out-at-a-time is its limit.
				if (move != null && move.Special != SpecialKind.Walker) moves.Add(move);
			}

			foreach (MoveData weak in moves)
			{
				foreach (MoveData strong in moves)
				{
					if (TotalDamage(weak) + 2.0f > TotalDamage(strong)) continue;
					if (TotalFrames(weak) < TotalFrames(strong) + 3) continue;
					GD.PushWarning($"RegressionChecks: {fighter.DisplayName} '{weak.MoveName}' "
						+ $"({TotalDamage(weak):0.0} dmg, {TotalFrames(weak)}f) is slower than the stronger "
						+ $"'{strong.MoveName}' ({TotalDamage(strong):0.0} dmg, {TotalFrames(strong)}f)");
				}
			}

			moves.Sort((a, b) => TotalFrames(b).CompareTo(TotalFrames(a)));
			var line = new System.Text.StringBuilder($"RegressionChecks: speed {fighter.DisplayName,-9}");
			foreach (MoveData move in moves) line.Append($" {move.MoveName}={TotalDamage(move):0}/{TotalFrames(move)}f");
			GD.Print(line.ToString());
		}
	}

	/// <summary>
	/// Every sound is on disk and every loop loops, then the sound each fighter's moves were
	/// given. A missing file or a loop that plays once is silence, which nothing else would ever
	/// report; and since a move's sound is picked from its data, the list is the only place to
	/// see that a new fighter's sword actually goes shing. See .ai/audio-direction.md.
	/// </summary>
	static void CheckSounds()
	{
		foreach (string name in SfxCatalog.AllNames)
		{
			if (!ResourceLoader.Exists(SfxCatalog.PathFor(name)))
			{
				GD.PushError($"RegressionChecks: sound '{name}' is missing - run python tools/audio/build.py");
			}
		}

		var loops = new System.Collections.Generic.List<string> { SfxCatalog.PathFor("smash_charge"), $"res://assets/music/{MusicPlayer.Menu}.wav",
			$"res://assets/music/{MusicPlayer.Battle}.wav", $"res://assets/music/{MusicPlayer.Story}.wav",
			$"res://assets/music/{MusicPlayer.Boss}.wav" };
		// Every stage's own battle music.
		for (int i = 0; i < StageCatalog.Count; i++)
		{
			string music = $"res://assets/music/{StageCatalog.Get(i).Music}.wav";
			if (!loops.Contains(music)) loops.Add(music);
		}
		foreach (string path in loops)
		{
			if (!ResourceLoader.Exists(path))
			{
				GD.PushError($"RegressionChecks: {path} is missing - run python tools/audio/build.py --music");
				continue;
			}
			// Loaded raw, not through SfxPlayer.Load, which would mend it and hide the problem.
			if (ResourceLoader.Load<AudioStream>(path) is AudioStreamWav wav
				&& wav.LoopMode == AudioStreamWav.LoopModeEnum.Disabled)
			{
				GD.PushWarning($"RegressionChecks: {path} imported without its loop - SfxPlayer.Load "
					+ "patches it, but check edit/loop_mode in its .import file");
			}
		}
		// The sting is the one track that must not loop: looped, a story's every win plays forever.
		string sting = $"res://assets/music/{MusicPlayer.Victory}.wav";
		if (!ResourceLoader.Exists(sting))
		{
			GD.PushError($"RegressionChecks: {sting} is missing - run python tools/audio/build.py --music");
		}
		else if (ResourceLoader.Load<AudioStream>(sting) is AudioStreamWav stingWav
			&& stingWav.LoopMode != AudioStreamWav.LoopModeEnum.Disabled)
		{
			GD.PushError($"RegressionChecks: {sting} loops - check edit/loop_mode in its .import file");
		}

		for (int i = 0; i < FighterCatalog.Count; i++)
		{
			FighterData fighter = FighterCatalog.Get(i);
			var line = new System.Text.StringBuilder($"RegressionChecks: sounds {fighter.DisplayName,-9}");
			foreach (MoveSlot slot in System.Enum.GetValues(typeof(MoveSlot)))
			{
				MoveData move = fighter.Move(slot);
				if (move == null) continue;
				SfxCatalog.Cue cue = SfxCatalog.ForMove(move, Mathf.Max(1, move.StartupFrames - 3));
				line.Append($" {slot}={(cue.IsNone ? "-" : cue.Name.Replace("special_", "sp_").Replace("swing_", ""))}");
			}
			GD.Print(line.ToString());
		}
	}

	/// <summary>Higher percent must always mean further launch, or the core rule is broken.</summary>
	static void CheckKnockbackIsMonotonic()
	{
		float previous = -1.0f;
		for (float percent = 0.0f; percent <= 200.0f; percent += 10.0f)
		{
			float kb = Knockback.Compute(percent, 10.0f, 100.0f, 30.0f, 1.0f);
			if (kb <= previous)
			{
				GD.PushError($"RegressionChecks: knockback not monotonic at {percent}% ({kb} <= {previous})");
				return;
			}
			previous = kb;
		}

		if (Knockback.HitstunFrames(10.0f) < 1)
		{
			GD.PushError("RegressionChecks: hitstun must always be at least one frame");
		}
	}

	/// <summary>A heavier fighter must fly less from an identical hit.</summary>
	static void CheckWeightReducesKnockback()
	{
		float light = Knockback.Compute(80.0f, 12.0f, 80.0f, 30.0f, 1.0f);
		float heavy = Knockback.Compute(80.0f, 12.0f, 130.0f, 30.0f, 1.0f);

		if (heavy >= light)
		{
			GD.PushError($"RegressionChecks: weight is not reducing knockback (light {light:0.0}, heavy {heavy:0.0})");
		}
	}

	/// <summary>
	/// A move with high base knockback AND high growth is always the right choice, which
	/// flattens the whole game. See .ai/fighting-design.md.
	/// </summary>
	/// <summary>
	/// Every up-special must give real vertical recovery. A fighter who cannot get back to the
	/// stage from below is unplayable whatever else its kit does, so this is checked rather
	/// than trusted - it is the easiest rule to break while designing a cool move.
	/// </summary>
	static void CheckEveryUpSpecialRecovers()
	{
		for (int i = 0; i < FighterCatalog.Count; i++)
		{
			FighterData fighter = FighterCatalog.Get(i);
			MoveData up = fighter.Move(MoveSlot.UpSpecial);

			if (up == null)
			{
				GD.PushError($"RegressionChecks: {fighter.DisplayName} has no up-special");
				continue;
			}

			if (up.Special != SpecialKind.Recovery)
			{
				GD.PushError($"RegressionChecks: {fighter.DisplayName} up-special '{up.MoveName}' "
					+ "is not a Recovery archetype");
			}

			// It has to beat a standing jump, or it is not a recovery, it is a small hop. Flight
			// rises slowly for a long time, so for that it is the height gained that counts.
			if (up.Flight)
			{
				float flown = up.SpecialRise * up.ActiveFrames / 60.0f;
				float jump = fighter.JumpForce * Tuning.JumpScale;
				float jumped = jump * jump / (2.0f * fighter.Gravity * Tuning.GravityScale);
				if (flown < jumped * 1.5f)
				{
					GD.PushError($"RegressionChecks: {fighter.DisplayName} flies {flown:0}px up, "
						+ $"not enough against a jump of {jumped:0}px");
				}
			}
			else if (up.SpecialRise < fighter.JumpForce * 0.8f)
			{
				GD.PushError($"RegressionChecks: {fighter.DisplayName} up-special rise "
					+ $"{up.SpecialRise:0} is too weak against a jump of {fighter.JumpForce:0}");
			}
		}
	}

	/// <summary>
	/// No fighter is above average in both weight and run speed. That single constraint is what
	/// prevents the character who is simply better than everyone else.
	/// </summary>
	static void CheckWeightSpeedRule()
	{
		float mediumRunSpeed = new FighterData().RunSpeed;

		for (int i = 0; i < FighterCatalog.Count; i++)
		{
			FighterData fighter = FighterCatalog.Get(i);
			if (WeightProfiles.BreaksWeightSpeedRule(fighter.Weight, fighter.RunSpeed, mediumRunSpeed))
			{
				GD.PushError($"RegressionChecks: {fighter.DisplayName} is Heavy AND faster than "
					+ $"medium ({fighter.RunSpeed:0} > {mediumRunSpeed:0})");
			}
		}
	}

	/// <summary>Every fighter needs a full moveset; a null slot is a move that does nothing.</summary>
	static void CheckMovesetsAreComplete()
	{
		for (int i = 0; i < FighterCatalog.Count; i++)
		{
			FighterData fighter = FighterCatalog.Get(i);
			for (var slot = MoveSlot.Jab; slot < MoveSlot.Count; slot++)
			{
				if (fighter.Move(slot) == null)
				{
					GD.PushError($"RegressionChecks: {fighter.DisplayName} has no {slot}");
				}
			}
		}
	}

	static void CheckNoMoveIsAlwaysCorrect()
	{
		for (int i = 0; i < FighterCatalog.Count; i++)
		{
			FighterData fighter = FighterCatalog.Get(i);
			for (var slot = MoveSlot.Jab; slot < MoveSlot.Count; slot++)
			{
				MoveData move = fighter.Move(slot);
				if (move != null) CheckMove(move);
			}
		}

		static void CheckMove(MoveData move)
		{
			if (move.BaseKnockback > 45.0f && move.KnockbackGrowth > 1.2f)
			{
				GD.PushWarning(
					$"RegressionChecks: '{move.MoveName}' has high base ({move.BaseKnockback}) AND "
					+ $"high growth ({move.KnockbackGrowth}) - it will always be the correct choice");
			}

			if (move.StartupFrames < 1 || move.ActiveFrames < 1 || move.EndlagFrames < 1)
			{
				GD.PushError($"RegressionChecks: '{move.MoveName}' has a zero-length frame window");
			}
		}
	}

	/// <summary>
	/// Prints the percent at which each move starts KOing each fighter from the edge of the
	/// stage, by simulating the launch rather than by estimating a distance.
	///
	/// The estimate this replaced ignored gravity, which was survivable while gravity was low
	/// and became actively misleading once it nearly doubled: how far a launch carries depends
	/// on how long the victim stays in the air, so a heavier-falling game KOs later from the
	/// same knockback. A number that does not move when the thing it measures does is worse
	/// than no number.
	///
	/// Assumes the victim never recovers and never uses DI - this is the easiest case for the
	/// attacker, so read it as the floor of the real KO percent.
	/// </summary>
	static void PrintCalibrationTable()
	{
		GD.Print("RegressionChecks: ---- KO percents (no DI, no recovery) ----");

		for (int a = 0; a < FighterCatalog.Count; a++)
		{
			FighterData attacker = FighterCatalog.Get(a);
			FighterData victim = FighterCatalog.Get((a + 1) % FighterCatalog.Count);

			GD.Print($"RegressionChecks: -- {attacker.DisplayName} "
				+ $"({WeightProfiles.Describe(attacker.Weight)}) vs {victim.DisplayName} --");

			foreach (MoveSlot slot in new[]
			{
				MoveSlot.Jab, MoveSlot.ForwardTilt, MoveSlot.BackAir, MoveSlot.DownAir,
				MoveSlot.DashAttack, MoveSlot.ForwardSmash, MoveSlot.UpSmash, MoveSlot.DownSmash,
				MoveSlot.NeutralSpecial, MoveSlot.SideSpecial,
				MoveSlot.UpSpecial, MoveSlot.DownSpecial,
			})
			{
				MoveData move = attacker.Move(slot);
				if (move != null) Report(move.MoveName, move, victim);

				// A choice of moves is only as strong as what is on offer, so list each one.
				if (move != null) foreach (MoveData choice in move.Choices) if (choice != null) Report("  " + choice.MoveName, choice, victim);

				// Everyone's throws, after their specials.
				if (slot == MoveSlot.DownSpecial)
				{
					foreach (MoveData throwMove in attacker.Throws) Report("  " + throwMove.MoveName, throwMove, victim);
				}

				// A command grab hits with what follows it - DoomBot's kick, the cut EdgeLord arrives
				// with up his chain - and a vent with however hot he is.
				if (move?.GrabThrow != null)
				{
					Report("  " + move.GrabThrow.MoveName, move.GrabThrow, victim);
				}
				if (move?.Special == SpecialKind.Vent)
				{
					foreach (float heat in new[] { 0.1f, 0.5f, 1.0f })
					{
						Report($"  at {Mathf.RoundToInt(heat * 100.0f)}% heat", Heat.VentAt(move, heat), victim);
					}
				}
			}
		}

		void Report(string label, MoveData move, FighterData victim)
		{
			int ko = FindKoPercent(move, victim, out string edge);
			// A spike kills by sending people below the stage, and this simulation only counts
			// clean side and top launches, so it cannot see those. Say so rather than printing
			// a number that looks like the move is weak.
			string verdict = move.Spikes
				? "spikes - not measurable here"
				: ko < 0 ? "never KOs below 300%" : $"KOs from {ko}% ({edge})";
			int hitstun = Knockback.HitstunFrames(Knockback.Compute(
				100.0f + move.Damage, move.Damage, victim.BodyWeight,
				move.BaseKnockback, move.KnockbackGrowth));
			GD.Print($"RegressionChecks:   {label,-14} | {verdict,-28} | {move.Damage,5:0.0} dmg | {move.StartupFrames,2} startup");
		}
	}

	static int FindKoPercent(MoveData move, FighterData victim, out string edge)
	{
		for (int percent = 0; percent <= 300; percent += 5)
		{
			if (SimulateLaunch(move, victim, percent, out edge)) return percent;
		}
		edge = "";
		return -1;
	}

	/// <summary>
	/// Flies a victim from the edge of the stage and reports whether the hit launches them
	/// clean off the side or the top.
	///
	/// Falling off the BOTTOM is deliberately counted as survived. Every hit pushes a victim
	/// off the edge eventually if you simulate long enough and never let them recover, so
	/// counting bottom falls made every move read as a 0% kill and told us nothing. The useful
	/// question for a Smash-like is "at what percent does this launch someone clean off the
	/// side", and that is what this measures. Landing back on the stage, or descending below
	/// it into recovery range, both count as survived.
	/// </summary>
	static bool SimulateLaunch(MoveData move, FighterData victim, float startPercent, out string edge)
	{
		// Measured against the default stage, which is the one the KO percents are quoted for.
		StageData stage = StageCatalog.FridgeDoor();
		const float stageEdge = 620.0f;

		float percentAfter = startPercent + move.Damage;
		float knockback = Knockback.Compute(
			percentAfter, move.Damage, victim.BodyWeight, move.BaseKnockback, move.KnockbackGrowth);

		Vector2 velocity = Knockback.LaunchVelocity(
			knockback, move.LaunchAngleDegrees, 1, Vector2.Zero);
		// Toward the edge, whichever way the move sends people: a back air is thrown with his back
		// to the edge, and launches behind him.
		velocity.X = Mathf.Abs(velocity.X);
		Vector2 position = new Vector2(stageEdge, 0.0f);

		int hitstun = Knockback.HitstunFrames(knockback);
		const float Dt = 1.0f / 60.0f;
		const float RecoveryDepth = 420.0f;

		for (int frame = 0; frame < 300; frame++)
		{
			float horizontalDrag = frame < hitstun ? Tuning.LaunchDecay * Tuning.GravityScale : 320.0f;
			velocity.X = Mathf.MoveToward(velocity.X, 0.0f, horizontalDrag * Dt);
			velocity.Y = Mathf.Min(victim.MaxFallSpeed, velocity.Y + victim.Gravity * Tuning.GravityScale * Dt);
			position += velocity * Dt;

			// The side and top only KO a fighter still in hitstun (see MatchManager), so a
			// launch that is still flying when hitstun ends has been survived.
			if (frame >= hitstun) break;
			if (position.X > stage.BlastZone.End.X || position.X < stage.BlastZone.Position.X)
			{
				edge = "side";
				return true;
			}
			if (position.Y < stage.BlastZone.Position.Y)
			{
				edge = "top";
				return true;
			}

			// Back on the stage floor, or far enough below it that this is a recovery
			// situation rather than a launch. Either way the hit did not kill.
			bool overStage = Mathf.Abs(position.X) <= stageEdge;
			if (velocity.Y > 0.0f && ((overStage && position.Y >= 0.0f) || position.Y > RecoveryDepth))
			{
				break;
			}
		}

		edge = "";
		return false;
	}
}
