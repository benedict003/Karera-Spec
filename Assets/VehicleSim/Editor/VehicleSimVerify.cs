using System;
using System.Globalization;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using KareraSpec;

namespace VehicleSim.Editor
{
    /// <summary>
    /// Section 13 Acceptance Tests for VehicleSim (batchmode + Editor menu).
    /// Runs physics at dt = 1/240 using Unity's Physics.Simulate in lockstep
    /// with VehicleSimBody.StepPhysics(dt).
    /// </summary>
    public static class VehicleSimVerify
    {
        sealed class TestReport
        {
            public int Pass;
            public int Fail;
        }

        [MenuItem("VehicleSim/Run All Acceptance Tests")]
        public static void RunAll()
        {
            RunMilestone1();
            RunMilestone2();
            RunMilestone3();
            RunMilestone4();
            RunMilestone5();
            RunMilestone6();
            RunMilestone7();
        }

        [MenuItem("VehicleSim/Run Milestone 6 Acceptance Tests (Assists, Rewind, Surfaces, AI, PI)")]
        public static void RunMilestone6()
        {
            var report = new TestReport();
            Debug.Log("VEHICLESIM START Milestone 6 (Sections 9-12 Assists, Rewind, Surfaces, AI, Performance Index)");
            RunGuarded(report, "A.tcs_esc_bicycle_model", r => TestTcsEscBicycle(r));
            RunGuarded(report, "B.rewind_ring_buffer", r => TestRewindRingBuffer(r));
            RunGuarded(report, "C.surfaces_weather_and_rolling_resistance", r => TestSurfacesWeather(r));
            RunGuarded(report, "D.ai_speed_profile_pure_pursuit_pid", r => TestAiSpeedProfile(r));
            RunGuarded(report, "E.performance_index_classes", r => TestPerformanceIndex(r));
            Debug.Log($"VEHICLESIM SUMMARY pass={report.Pass} fail={report.Fail}");
            if (report.Fail > 0)
                throw new Exception($"VehicleSim Milestone 6 failed ({report.Fail} check(s) failed).");
        }

        [MenuItem("VehicleSim/Run Milestone 7 Acceptance Tests (Framerate, Game Integration)")]
        public static void RunMilestone7()
        {
            var report = new TestReport();
            Debug.Log("VEHICLESIM START Milestone 7 (Section 13 Framerate Independence + KareraSpec Integration)");
            RunGuarded(report, "A.framerate_independence_30_60_144", r => TestFramerateIndependence(r));
            RunGuarded(report, "B.catalogue_adapter_and_factory_integration", r => TestCatalogueIntegration(r));
            RunGuarded(report, "C.game_facade_drive_steer_brake_reverse", r => TestGameFacadeDrive(r));
            Debug.Log($"VEHICLESIM SUMMARY pass={report.Pass} fail={report.Fail}");
            if (report.Fail > 0)
                throw new Exception($"VehicleSim Milestone 7 failed ({report.Fail} check(s) failed).");
        }

        [MenuItem("VehicleSim/Run Milestone 1 Acceptance Tests")]
        public static void RunMilestone1()
        {
            var report = new TestReport();
            Debug.Log("VEHICLESIM START Milestone 1 (Chassis, Input, Steering, Suspension, ARB)");

            RunGuarded(report, "A.static_load_sum_and_no_wheelcollider", r => TestStaticLoadSum(r));
            RunGuarded(report, "B.settle_after_drop", r => TestSettleAfterDrop(r));
            RunGuarded(report, "C.arb_and_steering_ackermann", r => TestArbAndSteering(r));

            Debug.Log($"VEHICLESIM SUMMARY pass={report.Pass} fail={report.Fail}");
            if (report.Fail > 0)
                throw new Exception($"VehicleSim Milestone 1 failed ({report.Fail} check(s) failed).");
        }

        [MenuItem("VehicleSim/Run Milestone 2 Acceptance Tests (Drivetrain)")]
        public static void RunMilestone2()
        {
            var report = new TestReport();
            Debug.Log("VEHICLESIM START Milestone 2 (Section 5 Drivetrain)");

            RunGuarded(report, "A.engine_300hp_and_limiter", r => TestEngine300HpAndLimiter(r));
            RunGuarded(report, "B.clutch_gearbox_shift", r => TestClutchGearboxShift(r));
            RunGuarded(report, "C.differentials_open_lsd_locked_awd", r => TestDifferentials(r));
            RunGuarded(report, "D.section13_drivetrain_envelope", r => TestDrivetrainEnvelope(r));

            Debug.Log($"VEHICLESIM SUMMARY pass={report.Pass} fail={report.Fail}");
            if (report.Fail > 0)
                throw new Exception($"VehicleSim Milestone 2 failed ({report.Fail} check(s) failed).");
        }

        [MenuItem("VehicleSim/Run Milestone 3 Acceptance Tests (Tires & Wheel Spin)")]
        public static void RunMilestone3()
        {
            var report = new TestReport();
            Debug.Log("VEHICLESIM START Milestone 3 (Sections 3 & 4 Tires & Wheel Rotation)");

            RunGuarded(report, "A.full_3d_zero_to_100_kmh", r => TestFull3DZeroTo100Kmh(r));
            RunGuarded(report, "B.skidpad_lateral_g", r => TestSkidpadLateralG(r));
            RunGuarded(report, "C.standstill_drift_30s", r => TestStandstillDrift30s(r));
            RunGuarded(report, "D.friction_circle_and_pacejka", r => TestFrictionCircleAndLowSpeed(r));

            Debug.Log($"VEHICLESIM SUMMARY pass={report.Pass} fail={report.Fail}");
            if (report.Fail > 0)
                throw new Exception($"VehicleSim Milestone 3 failed ({report.Fail} check(s) failed).");
        }

        [MenuItem("VehicleSim/Run Milestone 4 Acceptance Tests (Brakes & ABS)")]
        public static void RunMilestone4()
        {
            var report = new TestReport();
            Debug.Log("VEHICLESIM START Milestone 4 (Sections 4 & 6 Brakes & ABS)");

            RunGuarded(report, "A.braking_100_to_0_distance", r => TestBraking100To0Distance(r));
            RunGuarded(report, "B.abs_cycling_and_no_wheel_reversal", r => TestAbsAndNoWheelReversal(r));
            RunGuarded(report, "C.handbrake_rear_lock", r => TestHandbrakeRearLock(r));

            Debug.Log($"VEHICLESIM SUMMARY pass={report.Pass} fail={report.Fail}");
            if (report.Fail > 0)
                throw new Exception($"VehicleSim Milestone 4 failed ({report.Fail} check(s) failed).");
        }

        [MenuItem("VehicleSim/Run Milestone 5 Acceptance Tests (Aero & Rolling Resistance)")]
        public static void RunMilestone5()
        {
            var report = new TestReport();
            Debug.Log("VEHICLESIM START Milestone 5 (Sections 7 & 3.6 Aero & Rolling Resistance)");

            RunGuarded(report, "A.full_3d_top_speed_250_kmh", r => TestFull3DTopSpeedAndAero(r));
            RunGuarded(report, "B.rolling_resistance_and_coastdown", r => TestRollingResistanceCoastdown(r));

            Debug.Log($"VEHICLESIM SUMMARY pass={report.Pass} fail={report.Fail}");
            if (report.Fail > 0)
                throw new Exception($"VehicleSim Milestone 5 failed ({report.Fail} check(s) failed).");
        }

        [MenuItem("VehicleSim/Create Milestone 1 Test Rig in Current Scene")]
        public static void CreateTestRigInScene()
        {
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "VehicleSim_TestGround";
            ground.transform.position = Vector3.zero;
            ground.transform.localScale = new Vector3(20f, 1f, 20f);

            var car = SpawnTestCar(new Vector3(0f, 1.0f, 0f));
            Selection.activeGameObject = car.gameObject;
            Debug.Log("[VehicleSim] Created VehicleSim_TestGround + VehicleSim_TestCar at y=1.0 m (1400 kg). Press Play to observe drop settle & steering.");
        }

        static VehicleSimBody SpawnTestCar(Vector3 startPos)
        {
            var root = new GameObject("VehicleSim_TestCar");
            root.transform.position = startPos;
            root.transform.rotation = Quaternion.identity;

            // Body collider sits well above ground even at full suspension compression.
            var bodyCol = root.AddComponent<BoxCollider>();
            bodyCol.center = new Vector3(0f, 0.38f, 0f);
            bodyCol.size = new Vector3(1.76f, 0.50f, 4.30f);

            var body = root.AddComponent<VehicleSimBody>();
            body.enforceFixedTimestep = false; // managed explicitly during batch tests; FixedUpdate uses Time.fixedDeltaTime in Play
            body.Initialize();

            var input = body.InputSubsystem;
            input.useScriptedInput = true;
            input.scriptedCommand = default;
            return body;
        }

        static void TestStaticLoadSum(TestReport report)
        {
            var prevMode = Physics.simulationMode;
            var prevDt = Time.fixedDeltaTime;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject ground = null;
            VehicleSimBody car = null;

            try
            {
                Physics.simulationMode = SimulationMode.Script;
                const float dt = 1f / 240f;

                ground = new GameObject("TestGround");
                var groundCol = ground.AddComponent<BoxCollider>();
                groundCol.center = new Vector3(0f, -0.5f, 0f);
                groundCol.size = new Vector3(100f, 1f, 100f);

                // Start near expected rest height (~0.494 m) and settle for 2.0 s.
                car = SpawnTestCar(new Vector3(0f, 0.52f, 0f));

                int steps = Mathf.RoundToInt(2.0f / dt);
                bool anyNaN = false;
                for (int s = 0; s < steps; s++)
                {
                    car.StepPhysics(dt);
                    Physics.Simulate(dt);
                    if (float.IsNaN(car.TotalNormalLoadN) || float.IsNaN(car.transform.position.y))
                    {
                        anyNaN = true;
                        break;
                    }
                }

                float expectedMg = car.config.massKg * Mathf.Abs(Physics.gravity.y);
                float actualLoad = car.TotalNormalLoadN;
                float relErr = Mathf.Abs(actualLoad - expectedMg) / expectedMg;
                int wheelColliderCount = car.GetComponentsInChildren<WheelCollider>(true).Length;

                // Also verify natural frequency & damping ratio from Section 2 guidelines.
                float mCorner = car.config.massKg * 0.25f;
                float natFreq = (1f / (2f * Mathf.PI)) * Mathf.Sqrt(car.config.springStiffness / mCorner);
                float cCrit = 2f * Mathf.Sqrt(car.config.springStiffness * mCorner);
                float bumpRatio = car.config.bumpDamper / cCrit;

                bool allGrounded = true;
                for (int i = 0; i < WheelIndex.Count; i++)
                    allGrounded &= car.Wheels[i].grounded;

                bool ok = !anyNaN && wheelColliderCount == 0 && allGrounded
                          && relErr <= 0.01f
                          && natFreq >= 1.3f && natFreq <= 2.0f
                          && bumpRatio >= 0.3f && bumpRatio <= 0.6f;

                Check(report, "A.static_load_sum_and_no_wheelcollider", ok,
                    $"sumFz={F(actualLoad)}N expected={F(expectedMg)}N err={F(relErr * 100f)}% " +
                    $"wheelColliders={wheelColliderCount} grounded={allGrounded} natFreq={F(natFreq)}Hz zetaBump={F(bumpRatio)}");
            }
            finally
            {
                if (car != null) UnityEngine.Object.DestroyImmediate(car.gameObject);
                if (ground != null) UnityEngine.Object.DestroyImmediate(ground);
                Physics.simulationMode = prevMode;
                Time.fixedDeltaTime = prevDt;
            }
        }

        static void TestSettleAfterDrop(TestReport report)
        {
            var prevMode = Physics.simulationMode;
            var prevDt = Time.fixedDeltaTime;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject ground = null;
            VehicleSimBody car = null;

            try
            {
                Physics.simulationMode = SimulationMode.Script;
                const float dt = 1f / 240f;

                ground = new GameObject("TestGround");
                var groundCol = ground.AddComponent<BoxCollider>();
                groundCol.center = new Vector3(0f, -0.5f, 0f);
                groundCol.size = new Vector3(100f, 1f, 100f);

                // Compute analytical rest y: mountY = R + (L_max - m_corner*g/k)
                float restY = 0.33f + (0.25f - (350f * 9.81f / 40000f));
                // Drop from 0.50 m above static rest height (all wheels airborne initially).
                car = SpawnTestCar(new Vector3(0f, restY + 0.50f, 0f));

                int totalSteps = Mathf.RoundToInt(3.0f / dt);
                float[] yHist = new float[totalSteps];
                float[] vyHist = new float[totalSteps];
                bool touchedDown = false;
                float touchdownTime = 0f;

                for (int s = 0; s < totalSteps; s++)
                {
                    car.StepPhysics(dt);
                    Physics.Simulate(dt);
                    yHist[s] = car.transform.position.y;
                    vyHist[s] = car.Rb.linearVelocity.y;
                    if (!touchedDown && car.Wheels[0].grounded)
                    {
                        touchedDown = true;
                        touchdownTime = s * dt;
                    }
                }

                float finalY = yHist[totalSteps - 1];
                // Count upward overshoots past restY + 5 mm after first reaching below restY.
                bool passedBelowRest = false;
                bool inOvershoot = false;
                int overshoots = 0;
                for (int s = 0; s < totalSteps; s++)
                {
                    if (!passedBelowRest && yHist[s] < finalY) passedBelowRest = true;
                    if (!passedBelowRest) continue;

                    if (!inOvershoot && yHist[s] > finalY + 0.005f)
                    {
                        inOvershoot = true;
                        overshoots++;
                    }
                    else if (inOvershoot && yHist[s] <= finalY + 0.002f)
                    {
                        inOvershoot = false;
                    }
                }

                // Settle time from drop release: earliest time after which |y - finalY| <= 0.005 m and |vy| <= 0.05 m/s.
                int lastUnsettled = totalSteps - 1;
                for (int s = totalSteps - 1; s >= 0; s--)
                {
                    if (Mathf.Abs(yHist[s] - finalY) > 0.005f || Mathf.Abs(vyHist[s]) > 0.05f)
                    {
                        lastUnsettled = s;
                        break;
                    }
                }
                float settleTime = (lastUnsettled + 1) * dt;
                float finalHorizSpeed = new Vector2(car.Rb.linearVelocity.x, car.Rb.linearVelocity.z).magnitude;

                bool ok = touchedDown && settleTime < 1.5f && overshoots <= 1
                          && Mathf.Abs(finalY - restY) < 0.005f
                          && finalHorizSpeed < 0.001f;

                Check(report, "B.settle_after_drop", ok,
                    $"touchdown={F(touchdownTime)}s settle={F(settleTime)}s overshoots={overshoots} " +
                    $"finalY={F(finalY)}m restY={F(restY)}m horizV={F(finalHorizSpeed)}m/s");
            }
            finally
            {
                if (car != null) UnityEngine.Object.DestroyImmediate(car.gameObject);
                if (ground != null) UnityEngine.Object.DestroyImmediate(ground);
                Physics.simulationMode = prevMode;
                Time.fixedDeltaTime = prevDt;
            }
        }

        static void TestArbAndSteering(TestReport report)
        {
            var go = new GameObject("VehicleSim_UnitCheck");
            try
            {
                var cfg = new VehicleSimConfig();
                var susp = go.AddComponent<VehicleSimSuspension>();
                var steer = go.AddComponent<VehicleSimSteering>();

                // 1. ARB load transfer test
                var wheels = new WheelSimState[WheelIndex.Count];
                for (int i = 0; i < WheelIndex.Count; i++)
                {
                    wheels[i].grounded = true;
                    wheels[i].fz = 3433.5f;
                }
                wheels[WheelIndex.FL].compression = 0.12f;
                wheels[WheelIndex.FR].compression = 0.06f;
                susp.StepAntiRollBars(cfg, wheels);

                float expectedDelta = cfg.antiRollFront * (0.12f - 0.06f);
                bool arbOk = Mathf.Abs((wheels[WheelIndex.FL].fz - 3433.5f) - expectedDelta) < 0.1f
                             && Mathf.Abs((3433.5f - wheels[WheelIndex.FR].fz) - expectedDelta) < 0.1f
                             && Mathf.Abs((wheels[WheelIndex.FL].fz + wheels[WheelIndex.FR].fz) - 6867f) < 0.1f;

                // 2. Steering: rate limit + speed sensitivity + Ackermann inner > outer
                const float dt = 1f / 240f;
                for (int i = 0; i < 480; i++) // 2 seconds full right at 0 m/s
                    steer.StepSteering(1f, 0f, dt, cfg, wheels);
                float lowSpeedFl = wheels[WheelIndex.FL].steerAngleRad;
                float lowSpeedFr = wheels[WheelIndex.FR].steerAngleRad;
                bool lowAckermannOk = lowSpeedFr > lowSpeedFl && lowSpeedFl > 0.4f;

                steer.ResetState();
                for (int i = 0; i < 480; i++) // 2 seconds full right at 35 m/s
                    steer.StepSteering(1f, 35f, dt, cfg, wheels);
                float highSpeedFr = wheels[WheelIndex.FR].steerAngleRad;
                bool speedSensOk = highSpeedFr < lowSpeedFr * 0.3f && highSpeedFr > 0.05f;

                bool ok = arbOk && lowAckermannOk && speedSensOk;
                Check(report, "C.arb_and_steering_ackermann", ok,
                    $"arbOk={arbOk} FL_low={F(lowSpeedFl * Mathf.Rad2Deg)}deg FR_low={F(lowSpeedFr * Mathf.Rad2Deg)}deg FR_high={F(highSpeedFr * Mathf.Rad2Deg)}deg");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        static void TestEngine300HpAndLimiter(TestReport report)
        {
            var cfg = new VehicleSimConfig();
            float peakWatts = 0f;
            float peakWattsRpm = 0f;
            for (float rpm = cfg.idleRpm; rpm < cfg.redlineRpm; rpm += 25f)
            {
                float t = VehicleSimDrivetrain.EvaluateTorqueCurve(rpm, cfg);
                float omega = rpm * (2f * Mathf.PI / 60f);
                float watts = t * omega;
                if (watts > peakWatts)
                {
                    peakWatts = watts;
                    peakWattsRpm = rpm;
                }
            }
            float peakHp = peakWatts / 745.7f;
            float limiterTorque = VehicleSimDrivetrain.EvaluateTorqueCurve(cfg.redlineRpm, cfg);
            bool ok = Mathf.Abs(peakHp - 300f) <= 6f && limiterTorque == 0f;
            Check(report, "A.engine_300hp_and_limiter", ok,
                $"peakPower={F(peakHp)}hp@{F(peakWattsRpm)}rpm limiterTorque={F(limiterTorque)}Nm");
        }

        static void TestClutchGearboxShift(TestReport report)
        {
            var go = new GameObject("VehicleSim_DrivetrainTest");
            try
            {
                var cfg = new VehicleSimConfig();
                var dt = cfg.physicsDt;
                var drive = go.AddComponent<VehicleSimDrivetrain>();
                drive.ResetState(cfg);

                var wheels = new WheelSimState[WheelIndex.Count];
                for (int i = 0; i < WheelIndex.Count; i++) wheels[i].radius = cfg.wheelRadiusM;

                var fullThrottle = new VehicleInputCommand { throttle = 1f };
                bool sawSlipAtLaunch = false;
                bool sawLockedClutch = false;
                bool sawShiftCut = false;
                bool upshiftedTo2 = false;
                float minPostShiftRpm = float.MaxValue;

                // Simulate driven rear wheels accelerating an effective vehicle inertia (m*R^2/2 per rear wheel).
                float iEff = cfg.massKg * cfg.wheelRadiusM * cfg.wheelRadiusM * 0.5f;
                int prevGear = drive.Gear;
                bool prevShifting = false;
                int steps = Mathf.RoundToInt(7.0f / dt);

                for (int s = 0; s < steps; s++)
                {
                    drive.StepDrivetrain(fullThrottle, dt, cfg, wheels);
                    if (s < 240 && drive.ClutchEngagement > 0.05f && drive.EngineRpm > 1500f && wheels[WheelIndex.RL].omega < 20f)
                        sawSlipAtLaunch = true;
                    if (!drive.IsShifting && drive.ClutchEngagement >= 0.99f && drive.Gear >= 2)
                        sawLockedClutch = true;
                    if (drive.IsShifting && Mathf.Abs(drive.GearboxOutputTorqueNm) < 1e-4f)
                        sawShiftCut = true;
                    if (drive.Gear > prevGear && drive.Gear == 2)
                        upshiftedTo2 = true;
                    if (prevShifting && !drive.IsShifting && drive.Gear >= 2)
                        minPostShiftRpm = Mathf.Min(minPostShiftRpm, drive.EngineRpm);
                    prevGear = drive.Gear;
                    prevShifting = drive.IsShifting;

                    float dOmegaL = (wheels[WheelIndex.RL].driveTorque / iEff) * dt;
                    float dOmegaR = (wheels[WheelIndex.RR].driveTorque / iEff) * dt;
                    wheels[WheelIndex.RL].omega += dOmegaL;
                    wheels[WheelIndex.RR].omega += dOmegaR;
                }

                // Reverse ratio check
                drive.ResetState(cfg);
                var revCmd = new VehicleInputCommand { throttle = 1f, shift = -1 };
                drive.StepDrivetrain(revCmd, dt, cfg, wheels); // enters Neutral
                drive.StepDrivetrain(revCmd, dt, cfg, wheels); // enters Reverse
                for (int s = 0; s < 80; s++)
                    drive.StepDrivetrain(new VehicleInputCommand { throttle = 1f }, dt, cfg, wheels);
                bool reverseOk = drive.Gear == -1 && wheels[WheelIndex.RL].driveTorque < -10f;

                bool ok = sawSlipAtLaunch && sawLockedClutch && sawShiftCut && upshiftedTo2
                          && minPostShiftRpm > cfg.peakTorqueRpm * 0.75f && reverseOk;
                Check(report, "B.clutch_gearbox_shift", ok,
                    $"slipLaunch={sawSlipAtLaunch} locked={sawLockedClutch} shiftCut={sawShiftCut} " +
                    $"upTo2={upshiftedTo2} minPostShiftRpm={F(minPostShiftRpm)} reverseOk={reverseOk}");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        static void TestDifferentials(TestReport report)
        {
            var cfg = new VehicleSimConfig();
            var wheels = new WheelSimState[WheelIndex.Count];

            // 1. Open diff
            cfg.driveLayout = DriveLayout.RWD;
            cfg.rearDiffType = DiffType.Open;
            wheels[WheelIndex.RL].omega = 50f;
            wheels[WheelIndex.RR].omega = 30f;
            VehicleSimDrivetrain.DistributeDriveTorque(400f, cfg, wheels);
            bool openOk = Mathf.Abs(wheels[WheelIndex.RL].driveTorque - 200f) < 0.01f
                          && Mathf.Abs(wheels[WheelIndex.RR].driveTorque - 200f) < 0.01f;

            // 2. LSD drive & coast
            cfg.rearDiffType = DiffType.Lsd;
            VehicleSimDrivetrain.DistributeDriveTorque(400f, cfg, wheels);
            bool lsdDriveOk = wheels[WheelIndex.RR].driveTorque > wheels[WheelIndex.RL].driveTorque
                              && Mathf.Abs((wheels[WheelIndex.RL].driveTorque + wheels[WheelIndex.RR].driveTorque) - 400f) < 0.01f;

            VehicleSimDrivetrain.DistributeDriveTorque(-200f, cfg, wheels);
            bool lsdCoastOk = Mathf.Abs((wheels[WheelIndex.RL].driveTorque + wheels[WheelIndex.RR].driveTorque) + 200f) < 0.01f;

            // 3. AWD center split + Locked axle equalization
            cfg.driveLayout = DriveLayout.AWD;
            cfg.frontDiffType = DiffType.Locked;
            cfg.rearDiffType = DiffType.Open;
            wheels[WheelIndex.FL].omega = 40f;
            wheels[WheelIndex.FR].omega = 44f;
            wheels[WheelIndex.RL].omega = 40f;
            wheels[WheelIndex.RR].omega = 40f;
            VehicleSimDrivetrain.DistributeDriveTorque(1000f, cfg, wheels);
            float fSum = wheels[WheelIndex.FL].driveTorque + wheels[WheelIndex.FR].driveTorque;
            float rSum = wheels[WheelIndex.RL].driveTorque + wheels[WheelIndex.RR].driveTorque;
            VehicleSimDrivetrain.EnforceLockedDifferentials(cfg, wheels);
            bool awdLockedOk = Mathf.Abs((fSum + rSum) - 1000f) < 0.01f
                               && Mathf.Abs(wheels[WheelIndex.FL].omega - 42f) < 0.01f
                               && Mathf.Abs(wheels[WheelIndex.FR].omega - 42f) < 0.01f;

            bool ok = openOk && lsdDriveOk && lsdCoastOk && awdLockedOk;
            Check(report, "C.differentials_open_lsd_locked_awd", ok,
                $"open={openOk} lsdDrive={lsdDriveOk} lsdCoast={lsdCoastOk} awdLocked={awdLockedOk}");
        }

        static void TestDrivetrainEnvelope(TestReport report)
        {
            var go = new GameObject("VehicleSim_EnvelopeTest");
            try
            {
                var cfg = new VehicleSimConfig();
                var dt = cfg.physicsDt;
                var drive = go.AddComponent<VehicleSimDrivetrain>();
                drive.ResetState(cfg);

                var wheels = new WheelSimState[WheelIndex.Count];
                for (int i = 0; i < WheelIndex.Count; i++) wheels[i].radius = cfg.wheelRadiusM;

                // 1D longitudinal check with realistic RWD rear traction cap (~9000 N) and drag (0.5*1.225*0.32*2.2*v^2).
                var cmd = new VehicleInputCommand { throttle = 1f };
                float v = 0f;
                float t0to100 = -1f;
                float maxV = 0f;
                int steps = Mathf.RoundToInt(40.0f / dt);

                for (int s = 0; s < steps; s++)
                {
                    float omegaWheel = v / cfg.wheelRadiusM;
                    wheels[WheelIndex.RL].omega = omegaWheel;
                    wheels[WheelIndex.RR].omega = omegaWheel;

                    drive.StepDrivetrain(cmd, dt, cfg, wheels);
                    float wheelTorqueSum = wheels[WheelIndex.RL].driveTorque + wheels[WheelIndex.RR].driveTorque;
                    float fDrive = Mathf.Min(wheelTorqueSum / cfg.wheelRadiusM, 9000f);
                    float fDrag = 0.5f * 1.225f * 0.32f * 2.2f * v * v;
                    float fRoll = 0.012f * cfg.massKg * 9.81f;
                    float a = (fDrive - fDrag - fRoll) / cfg.massKg;
                    v = Mathf.Max(0f, v + a * dt);
                    maxV = Mathf.Max(maxV, v);
                    if (t0to100 < 0f && v >= 100f / 3.6f)
                        t0to100 = (s + 1) * dt;
                }

                float topKmh = maxV * 3.6f;
                bool ok = t0to100 >= 4.5f && t0to100 <= 6.5f && topKmh >= 225f && topKmh <= 275f;
                Check(report, "D.section13_drivetrain_envelope", ok,
                    $"0to100={F(t0to100)}s topSpeed={F(topKmh)}km/h gear={drive.Gear} rpm={F(drive.EngineRpm)}");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        static void TestFull3DZeroTo100Kmh(TestReport report)
        {
            var prevMode = Physics.simulationMode;
            var prevDt = Time.fixedDeltaTime;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject ground = null;
            VehicleSimBody car = null;

            try
            {
                Physics.simulationMode = SimulationMode.Script;
                const float dt = 1f / 240f;

                ground = new GameObject("TestGround");
                var groundCol = ground.AddComponent<BoxCollider>();
                groundCol.center = new Vector3(0f, -0.5f, 1000f);
                groundCol.size = new Vector3(200f, 1f, 3000f);

                float restY = 0.33f + (0.25f - (350f * 9.81f / 40000f));
                car = SpawnTestCar(new Vector3(0f, restY, 0f));

                // Let suspension settle briefly (0.25 s) at idle before launch.
                for (int s = 0; s < 60; s++)
                {
                    car.StepPhysics(dt);
                    Physics.Simulate(dt);
                }

                car.InputSubsystem.scriptedCommand = new VehicleInputCommand { throttle = 1f };
                float t0to100 = -1f;
                float maxPitchDeg = 0f;
                float maxSpeedKmh = 0f;
                bool anyNaN = false;
                int maxSteps = Mathf.RoundToInt(10.0f / dt);

                for (int s = 0; s < maxSteps; s++)
                {
                    car.StepPhysics(dt);
                    Physics.Simulate(dt);

                    Vector3 v = car.Rb.linearVelocity;
                    if (float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z)) { anyNaN = true; break; }

                    float fwdSpeed = Vector3.Dot(v, car.transform.forward);
                    maxSpeedKmh = Mathf.Max(maxSpeedKmh, fwdSpeed * 3.6f);
                    float pitch = Mathf.DeltaAngle(0f, car.transform.eulerAngles.x);
                    maxPitchDeg = Mathf.Max(maxPitchDeg, Mathf.Abs(pitch));

                    if (t0to100 < 0f && fwdSpeed >= 100f / 3.6f)
                    {
                        t0to100 = (s + 1) * dt;
                        break;
                    }
                }

                bool ok = !anyNaN && t0to100 >= 4.95f && t0to100 <= 6.05f;
                Check(report, "A.full_3d_zero_to_100_kmh", ok,
                    $"0to100={F(t0to100)}s (target 5.5s+-10%) maxPitch={F(maxPitchDeg)}deg gear={car.DrivetrainSubsystem.Gear} maxKmh={F(maxSpeedKmh)}");
            }
            finally
            {
                if (car != null) UnityEngine.Object.DestroyImmediate(car.gameObject);
                if (ground != null) UnityEngine.Object.DestroyImmediate(ground);
                Physics.simulationMode = prevMode;
                Time.fixedDeltaTime = prevDt;
            }
        }

        static void TestSkidpadLateralG(TestReport report)
        {
            var prevMode = Physics.simulationMode;
            var prevDt = Time.fixedDeltaTime;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject ground = null;
            VehicleSimBody car = null;

            try
            {
                Physics.simulationMode = SimulationMode.Script;
                const float dt = 1f / 240f;
                float g = Mathf.Abs(Physics.gravity.y);

                ground = new GameObject("TestGround");
                var groundCol = ground.AddComponent<BoxCollider>();
                groundCol.center = new Vector3(0f, -0.5f, 0f);
                groundCol.size = new Vector3(2000f, 1f, 2000f);

                float restY = 0.33f + (0.25f - (350f * 9.81f / 40000f));
                car = SpawnTestCar(new Vector3(0f, restY, 0f));

                // Phase 1: accelerate straight to ~21 m/s (~75 km/h).
                int accelSteps = Mathf.RoundToInt(3.5f / dt);
                car.InputSubsystem.scriptedCommand = new VehicleInputCommand { throttle = 1f };
                for (int s = 0; s < accelSteps; s++)
                {
                    car.StepPhysics(dt);
                    Physics.Simulate(dt);
                }

                // Phase 2: steady turn on skidpad for 6.0 s, holding ~20 m/s with smooth steer.
                int turnSteps = Mathf.RoundToInt(6.0f / dt);
                int measureStart = Mathf.RoundToInt(4.0f / dt);
                double latGSum = 0;
                double latGSqSum = 0;
                int measureCount = 0;
                float maxRollDeg = 0f;
                bool anyNaN = false;

                for (int s = 0; s < turnSteps; s++)
                {
                    float speed = car.Rb.linearVelocity.magnitude;
                    float throttleHold = Mathf.Clamp(0.22f + (20.5f - speed) * 0.10f, 0f, 0.75f);
                    float steerRamp = Mathf.Clamp01(s / (1.0f / dt)) * 0.42f;
                    car.InputSubsystem.scriptedCommand = new VehicleInputCommand
                    {
                        throttle = throttleHold,
                        steer = steerRamp
                    };

                    car.StepPhysics(dt);
                    Physics.Simulate(dt);

                    Vector3 v = car.Rb.linearVelocity;
                    if (float.IsNaN(v.x) || float.IsNaN(v.z)) { anyNaN = true; break; }

                    float roll = Mathf.Abs(Mathf.DeltaAngle(0f, car.transform.eulerAngles.z));
                    maxRollDeg = Mathf.Max(maxRollDeg, roll);

                    if (s >= measureStart)
                    {
                        float yawRate = Mathf.Abs(car.Rb.angularVelocity.y);
                        float latG = (v.magnitude * yawRate) / g;
                        latGSum += latG;
                        latGSqSum += latG * latG;
                        measureCount++;
                    }
                }

                float meanLatG = measureCount > 0 ? (float)(latGSum / measureCount) : 0f;
                float variance = measureCount > 0 ? Mathf.Max(0f, (float)(latGSqSum / measureCount) - meanLatG * meanLatG) : 99f;
                float stdLatG = Mathf.Sqrt(variance);

                bool ok = !anyNaN && meanLatG >= 1.0f && meanLatG <= 1.12f && stdLatG < 0.08f;
                Check(report, "B.skidpad_lateral_g", ok,
                    $"meanLatG={F(meanLatG)}g (target 1.0-1.1g) std={F(stdLatG)}g maxRoll={F(maxRollDeg)}deg speed={F(car.Rb.linearVelocity.magnitude)}m/s");
            }
            finally
            {
                if (car != null) UnityEngine.Object.DestroyImmediate(car.gameObject);
                if (ground != null) UnityEngine.Object.DestroyImmediate(ground);
                Physics.simulationMode = prevMode;
                Time.fixedDeltaTime = prevDt;
            }
        }

        static void TestStandstillDrift30s(TestReport report)
        {
            var prevMode = Physics.simulationMode;
            var prevDt = Time.fixedDeltaTime;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject ground = null;
            VehicleSimBody car = null;

            try
            {
                Physics.simulationMode = SimulationMode.Script;
                const float dt = 1f / 240f;

                ground = new GameObject("TestGround");
                var groundCol = ground.AddComponent<BoxCollider>();
                groundCol.center = new Vector3(0f, -0.5f, 0f);
                groundCol.size = new Vector3(200f, 1f, 200f);

                float restY = 0.33f + (0.25f - (350f * 9.81f / 40000f));
                car = SpawnTestCar(new Vector3(0f, restY, 0f));
                car.InputSubsystem.scriptedCommand = default;

                int totalSteps = Mathf.RoundToInt(30.0f / dt);
                int settleEnd = Mathf.RoundToInt(1.0f / dt);
                float maxSpeedAfterSettle = 0f;
                Vector3 posAtSettle = Vector3.zero;
                bool anyNaN = false;

                for (int s = 0; s < totalSteps; s++)
                {
                    car.StepPhysics(dt);
                    Physics.Simulate(dt);

                    Vector3 v = car.Rb.linearVelocity;
                    if (float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z)) { anyNaN = true; break; }
                    if (s == settleEnd) posAtSettle = car.transform.position;
                    if (s >= settleEnd) maxSpeedAfterSettle = Mathf.Max(maxSpeedAfterSettle, v.magnitude);
                }

                float finalSpeed = car.Rb.linearVelocity.magnitude;
                float driftDist = Vector3.Distance(posAtSettle, car.transform.position);
                bool ok = !anyNaN && maxSpeedAfterSettle < 0.01f && finalSpeed < 0.01f;
                Check(report, "C.standstill_drift_30s", ok,
                    $"maxSpeed={F(maxSpeedAfterSettle)}m/s finalSpeed={F(finalSpeed)}m/s driftDist={F(driftDist)}m");
            }
            finally
            {
                if (car != null) UnityEngine.Object.DestroyImmediate(car.gameObject);
                if (ground != null) UnityEngine.Object.DestroyImmediate(ground);
                Physics.simulationMode = prevMode;
                Time.fixedDeltaTime = prevDt;
            }
        }

        static void TestFrictionCircleAndLowSpeed(TestReport report)
        {
            var cfg = new VehicleSimConfig();
            float p1 = VehicleSimTires.EvaluatePacejka(1.0f, cfg.pacejkaB, cfg.pacejkaC, cfg.pacejkaE);
            float p5 = VehicleSimTires.EvaluatePacejka(5.0f, cfg.pacejkaB, cfg.pacejkaC, cfg.pacejkaE);
            bool pacejkaShapeOk = p1 >= 0.98f && p1 <= 1.01f && p5 < p1 && p5 > 0.7f;

            // Combined slip vector magnitude must not exceed Fmax
            float fMax = 1.08f * 3433.5f;
            float sx = 1.0f, sy = 1.0f;
            float s = Mathf.Sqrt(sx * sx + sy * sy);
            float fMag = fMax * VehicleSimTires.EvaluatePacejka(s, cfg.pacejkaB, cfg.pacejkaC, cfg.pacejkaE);
            float fx = fMag * (sx / s);
            float fy = -fMag * (sy / s);
            float combined = Mathf.Sqrt(fx * fx + fy * fy);
            bool circleOk = combined <= fMax + 1e-3f && Mathf.Abs(fx) < fMax && Mathf.Abs(fy) < fMax;

            bool ok = pacejkaShapeOk && circleOk;
            Check(report, "D.friction_circle_and_pacejka", ok,
                $"f(1)={F(p1)} f(5)={F(p5)} combined={F(combined)}N fMax={F(fMax)}N");
        }

        static void TestBraking100To0Distance(TestReport report)
        {
            var prevMode = Physics.simulationMode;
            var prevDt = Time.fixedDeltaTime;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject ground = null;
            VehicleSimBody car = null;

            try
            {
                Physics.simulationMode = SimulationMode.Script;
                const float dt = 1f / 240f;

                ground = new GameObject("TestGround");
                var groundCol = ground.AddComponent<BoxCollider>();
                groundCol.center = new Vector3(0f, -0.5f, 1000f);
                groundCol.size = new Vector3(200f, 1f, 3000f);

                float restY = 0.33f + (0.25f - (350f * 9.81f / 40000f));
                car = SpawnTestCar(new Vector3(0f, restY, 0f));

                // 1. Accelerate up to 100 km/h (27.7778 m/s)
                car.InputSubsystem.scriptedCommand = new VehicleInputCommand { throttle = 1f };
                int maxAccelSteps = Mathf.RoundToInt(9.0f / dt);
                bool reached100 = false;
                for (int s = 0; s < maxAccelSteps; s++)
                {
                    car.StepPhysics(dt);
                    Physics.Simulate(dt);
                    if (Vector3.Dot(car.Rb.linearVelocity, car.transform.forward) >= 100f / 3.6f)
                    {
                        reached100 = true;
                        break;
                    }
                }

                // 2. Full brake from 100 km/h to 0 km/h
                Vector3 brakeStartPos = car.transform.position;
                float brakeStartSpeed = Vector3.Dot(car.Rb.linearVelocity, car.transform.forward);
                car.InputSubsystem.scriptedCommand = new VehicleInputCommand { brake = 1f };

                int maxBrakeSteps = Mathf.RoundToInt(6.0f / dt);
                float stopDist = -1f;
                float stopTime = -1f;
                float minWheelOmega = float.MaxValue;
                bool sawAbs = false;
                bool anyNaN = false;

                for (int s = 0; s < maxBrakeSteps; s++)
                {
                    car.StepPhysics(dt);
                    Physics.Simulate(dt);

                    Vector3 v = car.Rb.linearVelocity;
                    if (float.IsNaN(v.x) || float.IsNaN(v.z)) { anyNaN = true; break; }
                    if (car.AssistsSubsystem.AbsActive) sawAbs = true;
                    for (int i = 0; i < WheelIndex.Count; i++)
                        minWheelOmega = Mathf.Min(minWheelOmega, car.Wheels[i].omega);

                    float fwdSpeed = Vector3.Dot(v, car.transform.forward);
                    if (fwdSpeed <= 0.1f)
                    {
                        stopDist = Vector3.Distance(brakeStartPos, car.transform.position);
                        stopTime = (s + 1) * dt;
                        break;
                    }
                }

                bool ok = !anyNaN && reached100 && stopDist >= 32f && stopDist <= 40f
                          && sawAbs && minWheelOmega >= -0.05f;
                Check(report, "A.braking_100_to_0_distance", ok,
                    $"startKmh={F(brakeStartSpeed * 3.6f)} stopDist={F(stopDist)}m (target ~36m) stopTime={F(stopTime)}s " +
                    $"absActive={sawAbs} minOmega={F(minWheelOmega)}rad/s");
            }
            finally
            {
                if (car != null) UnityEngine.Object.DestroyImmediate(car.gameObject);
                if (ground != null) UnityEngine.Object.DestroyImmediate(ground);
                Physics.simulationMode = prevMode;
                Time.fixedDeltaTime = prevDt;
            }
        }

        static void TestAbsAndNoWheelReversal(TestReport report)
        {
            var go = new GameObject("VehicleSim_BrakeUnitTest");
            try
            {
                var cfg = new VehicleSimConfig();
                var dt = cfg.physicsDt;
                var brakes = go.AddComponent<VehicleSimBrakes>();
                var assists = go.AddComponent<VehicleSimAssists>();
                assists.ResetState();

                var wheels = new WheelSimState[WheelIndex.Count];
                for (int i = 0; i < WheelIndex.Count; i++)
                {
                    wheels[i].grounded = true;
                    wheels[i].radius = cfg.wheelRadiusM;
                    wheels[i].fz = 3433.5f;
                    wheels[i].absPressure = 1f;
                }

                // 1. Verify zero-crossing guard: positive small omega must clamp to 0, never go negative
                wheels[WheelIndex.FL].omega = 4.0f;
                brakes.StepBrakes(new VehicleInputCommand { brake = 1f }, dt, cfg, assists, wheels);
                bool zeroClampPosOk = wheels[WheelIndex.FL].omega >= 0f && wheels[WheelIndex.FL].omega < 4.0f;

                wheels[WheelIndex.FR].omega = -4.0f;
                brakes.StepBrakes(new VehicleInputCommand { brake = 1f }, dt, cfg, assists, wheels);
                bool zeroClampNegOk = wheels[WheelIndex.FR].omega <= 0f && wheels[WheelIndex.FR].omega > -4.0f;

                // 2. Measure ABS cycling frequency on a simulated 20 m/s wheel under full brake
                assists.ResetState();
                float v = 20f;
                float omega = v / cfg.wheelRadiusM;
                float fMax = cfg.mu0 * 3500f;
                int steps = Mathf.RoundToInt(1.0f / dt);
                int dropTransitions = 0;
                bool wasDropping = false;
                float prevP = 1f;

                for (int s = 0; s < steps; s++)
                {
                    wheels[WheelIndex.FL].omega = omega;
                    wheels[WheelIndex.FL].vLong = v;
                    float kappa = (omega * cfg.wheelRadiusM - v) / v;
                    wheels[WheelIndex.FL].kappaF = kappa;

                    brakes.StepBrakes(new VehicleInputCommand { brake = 1f }, dt, cfg, assists, wheels);
                    float fx = Mathf.Clamp(kappa / cfg.kappaPeak, -1f, 1f) * fMax;
                    omega = Mathf.Max(0f, wheels[WheelIndex.FL].omega - (fx * cfg.wheelRadiusM / cfg.wheelInertia) * dt);
                    wheels[WheelIndex.FL].omega = omega;

                    assists.StepAssistsTelemetry(new VehicleInputCommand { brake = 1f }, dt, cfg, wheels);
                    float p = assists.AbsPressure[WheelIndex.FL];
                    bool dropping = p < prevP - 1e-4f;
                    if (dropping && !wasDropping) dropTransitions++;
                    wasDropping = dropping;
                    prevP = p;
                }

                // Target realistic cycling: ~10-25 Hz (spec notes 15-20 Hz)
                bool freqOk = dropTransitions >= 10 && dropTransitions <= 25;
                bool ok = zeroClampPosOk && zeroClampNegOk && freqOk;
                Check(report, "B.abs_cycling_and_no_wheel_reversal", ok,
                    $"zeroPosOk={zeroClampPosOk} zeroNegOk={zeroClampNegOk} absCyclesPerSec={dropTransitions}Hz");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        static void TestHandbrakeRearLock(TestReport report)
        {
            var go = new GameObject("VehicleSim_HandbrakeTest");
            try
            {
                var cfg = new VehicleSimConfig();
                var dt = cfg.physicsDt;
                var brakes = go.AddComponent<VehicleSimBrakes>();
                var assists = go.AddComponent<VehicleSimAssists>();
                assists.ResetState();

                var wheels = new WheelSimState[WheelIndex.Count];
                for (int i = 0; i < WheelIndex.Count; i++)
                {
                    wheels[i].radius = cfg.wheelRadiusM;
                    wheels[i].omega = 50f;
                }

                var hb = new VehicleInputCommand { handbrake = true };
                for (int s = 0; s < 30; s++)
                    brakes.StepBrakes(hb, dt, cfg, assists, wheels);

                bool frontFree = Mathf.Approximately(wheels[WheelIndex.FL].omega, 50f)
                                 && Mathf.Approximately(wheels[WheelIndex.FR].omega, 50f)
                                 && wheels[WheelIndex.FL].brakeTorque == 0f;
                bool rearLocked = wheels[WheelIndex.RL].omega < 1e-3f
                                  && wheels[WheelIndex.RR].omega < 1e-3f
                                  && Mathf.Approximately(wheels[WheelIndex.RL].brakeTorque, cfg.handbrakeTorqueNm);

                bool ok = frontFree && rearLocked;
                Check(report, "C.handbrake_rear_lock", ok,
                    $"frontOmega={F(wheels[WheelIndex.FL].omega)} rearOmega={F(wheels[WheelIndex.RL].omega)} rearTorque={F(wheels[WheelIndex.RL].brakeTorque)}Nm");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        static void TestFull3DTopSpeedAndAero(TestReport report)
        {
            var prevMode = Physics.simulationMode;
            var prevDt = Time.fixedDeltaTime;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject ground = null;
            VehicleSimBody car = null;

            try
            {
                Physics.simulationMode = SimulationMode.Script;
                const float dt = 1f / 240f;

                ground = new GameObject("TestGround");
                var groundCol = ground.AddComponent<BoxCollider>();
                groundCol.center = new Vector3(0f, -0.5f, 2500f);
                groundCol.size = new Vector3(200f, 1f, 6000f);

                float restY = 0.33f + (0.25f - (350f * 9.81f / 40000f));
                car = SpawnTestCar(new Vector3(0f, restY, 0f));
                car.InputSubsystem.scriptedCommand = new VehicleInputCommand { throttle = 1f };

                int steps = Mathf.RoundToInt(35.0f / dt);
                float maxSpeedMs = 0f;
                bool anyNaN = false;
                for (int s = 0; s < steps; s++)
                {
                    car.StepPhysics(dt);
                    Physics.Simulate(dt);
                    Vector3 v = car.Rb.linearVelocity;
                    if (float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z)) { anyNaN = true; break; }
                    maxSpeedMs = Mathf.Max(maxSpeedMs, Vector3.Dot(v, car.transform.forward));
                }

                float finalSpeedMs = Vector3.Dot(car.Rb.linearVelocity, car.transform.forward);
                float topKmh = maxSpeedMs * 3.6f;
                float expectedDrag = 0.5f * car.config.airDensity * car.config.dragCoeff * car.config.frontalAreaM2 * finalSpeedMs * finalSpeedMs;
                float expectedDown = 0.5f * car.config.airDensity * car.config.liftCoeff * car.config.frontalAreaM2 * finalSpeedMs * finalSpeedMs;
                float staticMg = car.config.massKg * Mathf.Abs(Physics.gravity.y);

                bool dragMatch = Mathf.Abs(car.AeroSubsystem.LastDragForceN - expectedDrag) / Mathf.Max(1f, expectedDrag) < 0.02f;
                bool downMatch = Mathf.Abs(car.AeroSubsystem.LastDownforceN - expectedDown) / Mathf.Max(1f, expectedDown) < 0.02f;
                bool loadIncreased = car.TotalNormalLoadN > staticMg + expectedDown * 0.8f;

                bool ok = !anyNaN && topKmh >= 225f && topKmh <= 275f && dragMatch && downMatch && loadIncreased;
                Check(report, "A.full_3d_top_speed_250_kmh", ok,
                    $"topSpeed={F(topKmh)}km/h (target 250+-10%) drag={F(car.AeroSubsystem.LastDragForceN)}N downforce={F(car.AeroSubsystem.LastDownforceN)}N " +
                    $"loadSum={F(car.TotalNormalLoadN)}N gear={car.DrivetrainSubsystem.Gear}");
            }
            finally
            {
                if (car != null) UnityEngine.Object.DestroyImmediate(car.gameObject);
                if (ground != null) UnityEngine.Object.DestroyImmediate(ground);
                Physics.simulationMode = prevMode;
                Time.fixedDeltaTime = prevDt;
            }
        }

        static void TestRollingResistanceCoastdown(TestReport report)
        {
            var prevMode = Physics.simulationMode;
            var prevDt = Time.fixedDeltaTime;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject ground = null;
            VehicleSimBody car = null;

            try
            {
                Physics.simulationMode = SimulationMode.Script;
                const float dt = 1f / 240f;

                ground = new GameObject("TestGround");
                var groundCol = ground.AddComponent<BoxCollider>();
                groundCol.center = new Vector3(0f, -0.5f, 1000f);
                groundCol.size = new Vector3(200f, 1f, 3000f);

                float restY = 0.33f + (0.25f - (350f * 9.81f / 40000f));
                car = SpawnTestCar(new Vector3(0f, restY, 0f));

                // Accelerate to ~25 m/s, then lift throttle to coast with aero + rolling resistance + engine braking.
                car.InputSubsystem.scriptedCommand = new VehicleInputCommand { throttle = 1f };
                int accelSteps = Mathf.RoundToInt(4.5f / dt);
                for (int s = 0; s < accelSteps; s++)
                {
                    car.StepPhysics(dt);
                    Physics.Simulate(dt);
                }

                float coastStartSpeed = Vector3.Dot(car.Rb.linearVelocity, car.transform.forward);
                car.InputSubsystem.scriptedCommand = new VehicleInputCommand { throttle = 0f };
                int coastSteps = Mathf.RoundToInt(3.0f / dt);
                for (int s = 0; s < coastSteps; s++)
                {
                    car.StepPhysics(dt);
                    Physics.Simulate(dt);
                }

                float coastEndSpeed = Vector3.Dot(car.Rb.linearVelocity, car.transform.forward);
                float expectedRr = car.config.rollingResistanceCoeff * car.TotalNormalLoadN;
                float actualRr = car.AeroSubsystem.LastRollingResistanceN;
                bool rrMatch = Mathf.Abs(actualRr - expectedRr) / Mathf.Max(1f, expectedRr) < 0.02f;
                bool slowedSmoothly = coastEndSpeed > 0f && coastEndSpeed < coastStartSpeed - 2.0f;

                bool ok = rrMatch && slowedSmoothly;
                Check(report, "B.rolling_resistance_and_coastdown", ok,
                    $"coastStart={F(coastStartSpeed)}m/s coastEnd={F(coastEndSpeed)}m/s rr={F(actualRr)}N expectedRr={F(expectedRr)}N");
            }
            finally
            {
                if (car != null) UnityEngine.Object.DestroyImmediate(car.gameObject);
                if (ground != null) UnityEngine.Object.DestroyImmediate(ground);
                Physics.simulationMode = prevMode;
                Time.fixedDeltaTime = prevDt;
            }
        }

        static void TestTcsEscBicycle(TestReport report)
        {
            var go = new GameObject("VehicleSim_AssistTest");
            try
            {
                var rb = go.AddComponent<Rigidbody>();
                rb.useGravity = false;
                var assists = go.AddComponent<VehicleSimAssists>();
                assists.ResetState();
                var cfg = new VehicleSimConfig();
                float dt = cfg.physicsDt;
                var wheels = new WheelSimState[WheelIndex.Count];
                for (int i = 0; i < WheelIndex.Count; i++)
                {
                    wheels[i].radius = cfg.wheelRadiusM;
                    wheels[i].grounded = true;
                    wheels[i].vLong = 20f;
                }

                // TCS: driven-wheel slip cuts throttle.
                wheels[WheelIndex.RL].kappaRaw = 0.5f; wheels[WheelIndex.RL].kappaF = 0.5f;
                wheels[WheelIndex.RR].kappaRaw = 0.5f; wheels[WheelIndex.RR].kappaF = 0.5f;
                assists.StepAssistsTelemetry(new VehicleInputCommand { throttle = 1f }, dt, cfg, wheels, rb);
                bool tcsCut = assists.TcsActive && assists.TcsThrottleMultiplier < 0.99f
                              && assists.ApplyAssistInputs(new VehicleInputCommand { throttle = 1f }).throttle < 0.99f;
                wheels[WheelIndex.RL].kappaRaw = 0f; wheels[WheelIndex.RL].kappaF = 0f;
                wheels[WheelIndex.RR].kappaRaw = 0f; wheels[WheelIndex.RR].kappaF = 0f;
                for (int s = 0; s < 480; s++)
                    assists.StepAssistsTelemetry(new VehicleInputCommand { throttle = 1f }, dt, cfg, wheels, rb);
                bool tcsRecover = assists.TcsThrottleMultiplier > 0.99f;

                // ESC oversteer: yaw above bicycle-model target -> outer front (FL for a right turn).
                assists.ResetState();
                for (int i = 0; i < WheelIndex.Count; i++) wheels[i].steerAngleRad = 0f;
                wheels[WheelIndex.FL].steerAngleRad = 0.2f;
                wheels[WheelIndex.FR].steerAngleRad = 0.2f;
                rb.linearVelocity = new Vector3(0f, 0f, 20f);
                rb.angularVelocity = new Vector3(0f, 1.6f, 0f);
                for (int s = 0; s < 12; s++)
                    assists.StepAssistsTelemetry(new VehicleInputCommand { throttle = 1f }, dt, cfg, wheels, rb);
                bool overOk = assists.EscActive && assists.EscBrakeWheel == WheelIndex.FL
                              && assists.EscWheelBrakeTorque[WheelIndex.FL] > 1f
                              && assists.EscThrottleMultiplier < 0.99f;

                // ESC understeer: yaw below target -> inner rear (RR for a right turn).
                assists.ResetState();
                rb.angularVelocity = new Vector3(0f, 0.2f, 0f);
                for (int s = 0; s < 12; s++)
                    assists.StepAssistsTelemetry(new VehicleInputCommand { throttle = 1f }, dt, cfg, wheels, rb);
                bool underOk = assists.EscActive && assists.EscBrakeWheel == WheelIndex.RR
                               && assists.EscWheelBrakeTorque[WheelIndex.RR] > 1f;

                bool ok = tcsCut && tcsRecover && overOk && underOk;
                Check(report, "A.tcs_esc_bicycle_model", ok,
                    $"tcsCut={tcsCut} tcsRecover={tcsRecover} overOk={overOk} underOk={underOk} " +
                    $"escDesired={F(assists.YawRateDesired)}rad/s");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        static void TestRewindRingBuffer(TestReport report)
        {
            var prevMode = Physics.simulationMode;
            var prevDt = Time.fixedDeltaTime;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject ground = null;
            VehicleSimBody car = null;
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                const float dt = 1f / 240f;
                ground = new GameObject("TestGround");
                var groundCol = ground.AddComponent<BoxCollider>();
                groundCol.center = new Vector3(0f, -0.5f, 0f);
                groundCol.size = new Vector3(100f, 1f, 1000f);
                float restY = 0.33f + (0.25f - (350f * 9.81f / 40000f));
                car = SpawnTestCar(new Vector3(0f, restY, 0f));
                for (int s = 0; s < 60; s++) { car.StepPhysics(dt); Physics.Simulate(dt); }

                car.InputSubsystem.scriptedCommand = new VehicleInputCommand { throttle = 1f };
                for (int s = 0; s < 360; s++) { car.StepPhysics(dt); Physics.Simulate(dt); }
                Vector3 posA = car.transform.position;
                float speedA = car.Rb.linearVelocity.magnitude;
                for (int s = 0; s < 180; s++) { car.StepPhysics(dt); Physics.Simulate(dt); }
                Vector3 posB = car.transform.position;
                float speedB = car.Rb.linearVelocity.magnitude;
                float moved = Vector3.Distance(posA, posB);

                bool restored = car.TryRestoreRewind(0.75f);
                Vector3 posR = car.transform.position;
                float speedR = car.Rb.linearVelocity.magnitude;
                float dToA = Vector3.Distance(posR, posA);
                bool bufferOk = car.RewindSubsystem != null
                                && Mathf.Abs(car.RewindSubsystem.IntervalSec - 0.1f) < 1e-4f
                                && Mathf.Abs(car.RewindSubsystem.DurationSec - 15f) < 1e-4f
                                && car.RewindSubsystem.Capacity >= 152
                                && car.RewindSubsystem.Count <= car.RewindSubsystem.Capacity;
                bool ok = restored && bufferOk && moved > 1f && dToA < moved * 0.5f && speedR < speedB;
                Check(report, "B.rewind_ring_buffer", ok,
                    $"restored={restored} moved={F(moved)}m rewindErr={F(dToA)}m speed {F(speedA)}->{F(speedB)}->{F(speedR)} " +
                    $"capacity={car.RewindSubsystem.Capacity} count={car.RewindSubsystem.Count}");
            }
            finally
            {
                if (car != null) UnityEngine.Object.DestroyImmediate(car.gameObject);
                if (ground != null) UnityEngine.Object.DestroyImmediate(ground);
                Physics.simulationMode = prevMode;
                Time.fixedDeltaTime = prevDt;
            }
        }

        static void TestSurfacesWeather(TestReport report)
        {
            var dry = VehicleSimSurface.Get(VehicleSimSurfaceType.DryAsphalt);
            var wet = VehicleSimSurface.Get(VehicleSimSurfaceType.WetAsphalt);
            var gravel = VehicleSimSurface.Get(VehicleSimSurfaceType.Gravel);
            var dirt = VehicleSimSurface.Get(VehicleSimSurfaceType.Dirt);
            var snow = VehicleSimSurface.Get(VehicleSimSurfaceType.Snow);
            bool specGrips = Mathf.Abs(dry.GripMult - 1.0f) < 1e-4f && Mathf.Abs(wet.GripMult - 0.7f) < 1e-4f
                             && Mathf.Abs(gravel.GripMult - 0.6f) < 1e-4f && Mathf.Abs(dirt.GripMult - 0.65f) < 1e-4f
                             && Mathf.Abs(snow.GripMult - 0.3f) < 1e-4f;
            bool loosePeaks = gravel.KappaPeakMult > dry.KappaPeakMult && gravel.AlphaPeakMult > dry.AlphaPeakMult
                              && dirt.RollingResistanceCoeff > dry.RollingResistanceCoeff
                              && snow.GripMult < wet.GripMult;

            var cfg = new VehicleSimConfig();
            var wheel = new WheelSimState { surfaceInitialized = true, surfaceGrip = dry.GripMult };
            float dryGrip = VehicleSimTires.ComputeEffectiveGrip(cfg, wheel, 20f);
            wheel.surfaceGrip = wet.GripMult;
            float wetGrip = VehicleSimTires.ComputeEffectiveGrip(cfg, wheel, 20f);
            wheel.surfaceGrip = dry.GripMult;
            cfg.wetness = 1f;
            float rainGrip = VehicleSimTires.ComputeEffectiveGrip(cfg, wheel, 20f);
            cfg.wetness = 0f;
            cfg.waterDepthM = 0.02f;
            cfg.aquaplaningDepthRefM = 0.01f;
            cfg.aquaplaningCriticalSpeedMs = 22f;
            float aquaSlow = VehicleSimTires.ComputeEffectiveGrip(cfg, wheel, 20f);
            float aquaFast = VehicleSimTires.ComputeEffectiveGrip(cfg, wheel, 40f);
            bool gripOk = Mathf.Abs(dryGrip - 1.0f) < 0.01f && Mathf.Abs(wetGrip - 0.7f) < 0.01f
                          && Mathf.Abs(rainGrip - 0.7f) < 0.01f && Mathf.Abs(aquaSlow - 1.0f) < 0.01f
                          && aquaFast < 0.5f;

            var go = new GameObject("VehicleSim_AeroTest");
            try
            {
                var rb = go.AddComponent<Rigidbody>();
                rb.useGravity = false;
                var aero = go.AddComponent<VehicleSimAero>();
                var wheels = new WheelSimState[WheelIndex.Count];
                for (int i = 0; i < WheelIndex.Count; i++)
                {
                    wheels[i].grounded = true;
                    wheels[i].fz = 3500f;
                    wheels[i].vLong = 10f;
                    wheels[i].wheelForward = Vector3.forward;
                    wheels[i].hitPoint = Vector3.zero;
                    wheels[i].surfaceInitialized = true;
                    wheels[i].rollingResistanceCoeff = 0.025f;
                }
                cfg.waterDepthM = 0f;
                aero.StepAeroAndRollingResistance(go.transform, rb, cfg, wheels);
                float expectedRr = 4f * 0.025f * 3500f;
                bool rrOk = Mathf.Abs(aero.LastRollingResistanceN - expectedRr) < 2f && aero.LastRollingResistanceN > 100f;
                bool ok = specGrips && loosePeaks && gripOk && rrOk;
                Check(report, "C.surfaces_weather_and_rolling_resistance", ok,
                    $"specGrips={specGrips} loosePeaks={loosePeaks} grip {F(dryGrip)}/{F(wetGrip)}/{F(rainGrip)}/{F(aquaFast)} rr={F(aero.LastRollingResistanceN)}N expected={F(expectedRr)}N");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        static void TestAiSpeedProfile(TestReport report)
        {
            float[] curv = { 0f, 0f, 0f, 0.02f, 0f, 0f, 0f };
            float[] v = VehicleSimRaceLine.BuildSpeedProfile(curv, 5f, 1f, 9.81f, 0f, 8f, 4f, 0.9f, false, 80f);
            float vCorner = Mathf.Sqrt(0.9f * 9.81f / 0.02f);
            bool profileOk = v.Length == curv.Length && Mathf.Abs(v[3] - vCorner) < 0.05f
                             && v[2] < v[1] && v[2] > v[3] && v[4] > v[3]
                             && v[6] <= 80.01f;
            bool finite = true;
            for (int i = 0; i < v.Length; i++) finite &= !float.IsNaN(v[i]) && !float.IsInfinity(v[i]) && v[i] >= 0f;

            Vector3 origin = Vector3.zero;
            float steerStraight = VehicleSimRaceLine.PurePursuitSteer(origin, Vector3.forward, new Vector3(0f, 0f, 20f), 2.65f, 15f);
            float steerRight = VehicleSimRaceLine.PurePursuitSteer(origin, Vector3.forward, new Vector3(10f, 0f, 20f), 2.65f, 15f);
            float steerLeft = VehicleSimRaceLine.PurePursuitSteer(origin, Vector3.forward, new Vector3(-10f, 0f, 20f), 2.65f, 15f);
            float expectedRight = Mathf.Atan(2f * 2.65f * Mathf.Sin(Mathf.Atan2(10f, 20f)) / 15f);
            bool pursuitOk = Mathf.Abs(steerStraight) < 1e-3f && steerRight > 0.1f && steerLeft < -0.1f
                             && Mathf.Abs(steerRight - expectedRight) < 1e-4f;
            bool lookAheadOk = VehicleSimRaceLine.LookAheadDistance(20f, 0.5f, 5f) > 14.9f
                               && VehicleSimRaceLine.LookAheadDistance(0f, 0.5f, 5f) >= 5f;

            var pid = new VehicleSimPid { kp = 1f, ki = 1f, kd = 0f, integralLimit = 10f, outputMin = -10f, outputMax = 10f };
            pid.Reset();
            float u1 = pid.Update(5f, 0.1f);
            float u2 = pid.Update(5f, 0.1f);
            pid.Reset();
            float u0 = pid.Update(0f, 0.1f);
            bool pidOk = u1 > 4f && u2 > u1 && Mathf.Abs(u0) < 1e-4f;

            bool ok = finite && profileOk && pursuitOk && lookAheadOk && pidOk;
            Check(report, "D.ai_speed_profile_pure_pursuit_pid", ok,
                $"profileOk={profileOk} vCorner={F(v[3])} (target {F(vCorner)}) pursuitRight={F(steerRight)}rad pid={F(u1)}/{F(u2)}");
        }

        static void TestPerformanceIndex(TestReport report)
        {
            var baseline = new VehicleSimPerformanceIndex.Metrics
            {
                powerHp = 300f, massKg = 1400f, topSpeedKmh = 250f,
                lateralG = 1.05f, zeroTo100Sec = 5.5f, brakeG = 1.1f,
            };
            float basePi = VehicleSimPerformanceIndex.Compute(baseline);
            var baseClass = VehicleSimPerformanceIndex.Classify(basePi);
            var low = new VehicleSimPerformanceIndex.Metrics { powerHp = 60f, massKg = 1500f, topSpeedKmh = 140f, lateralG = 0.7f, zeroTo100Sec = 14f, brakeG = 0.7f };
            var high = new VehicleSimPerformanceIndex.Metrics { powerHp = 700f, massKg = 1200f, topSpeedKmh = 320f, lateralG = 1.5f, zeroTo100Sec = 3f, brakeG = 1.5f };
            float lowPi = VehicleSimPerformanceIndex.Compute(low);
            float highPi = VehicleSimPerformanceIndex.Compute(high);
            var faster = baseline; faster.powerHp += 100f;
            bool ok = basePi > 0f && basePi <= 1000f && baseClass == VehicleSimPerformanceIndex.Class.S1
                      && VehicleSimPerformanceIndex.Classify(lowPi) == VehicleSimPerformanceIndex.Class.D
                      && VehicleSimPerformanceIndex.Classify(highPi) == VehicleSimPerformanceIndex.Class.X
                      && VehicleSimPerformanceIndex.Compute(faster) > basePi
                      && VehicleSimPerformanceIndex.ClassName(VehicleSimPerformanceIndex.Class.S2) == "S2";
            Check(report, "E.performance_index_classes", ok,
                $"baselinePI={F(basePi)} class={VehicleSimPerformanceIndex.ClassName(baseClass)} lowPI={F(lowPi)} highPI={F(highPi)}");
        }

        static void TestFramerateIndependence(TestReport report)
        {
            var prevMode = Physics.simulationMode;
            var prevDt = Time.fixedDeltaTime;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject ground = null;
            VehicleSimBody car = null;
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                const float stepDt = 1f / 240f;
                const double dt = 1.0 / 240.0;
                ground = new GameObject("TestGround");
                var groundCol = ground.AddComponent<BoxCollider>();
                groundCol.center = new Vector3(0f, -0.5f, 1000f);
                groundCol.size = new Vector3(200f, 1f, 3000f);
                float restY = 0.33f + (0.25f - (350f * 9.81f / 40000f));

                int[] fps = { 30, 60, 144 };
                var endPos = new Vector3[3];
                var endSpeed = new float[3];
                var stepCounts = new int[3];
                for (int k = 0; k < fps.Length; k++)
                {
                    car = SpawnTestCar(new Vector3(0f, restY, 0f));
                    car.InputSubsystem.scriptedCommand = new VehicleInputCommand { throttle = 1f };
                    double acc = 0.0;
                    int steps = 0;
                    int frames = fps[k] * 2;
                    for (int f = 0; f < frames; f++)
                    {
                        acc += 1.0 / fps[k];
                        while (acc >= dt - 1e-9)
                        {
                            car.StepPhysics(stepDt);
                            Physics.Simulate(stepDt);
                            acc -= dt;
                            steps++;
                        }
                    }
                    endPos[k] = car.transform.position;
                    endSpeed[k] = Vector3.Dot(car.Rb.linearVelocity, car.transform.forward);
                    stepCounts[k] = steps;
                    UnityEngine.Object.DestroyImmediate(car.gameObject);
                    car = null;
                }

                float maxPosDelta = 0f, maxSpeedDelta = 0f;
                for (int k = 1; k < 3; k++)
                {
                    maxPosDelta = Mathf.Max(maxPosDelta, Vector3.Distance(endPos[0], endPos[k]));
                    maxSpeedDelta = Mathf.Max(maxSpeedDelta, Mathf.Abs(endSpeed[0] - endSpeed[k]));
                }
                bool ok = stepCounts[0] == 480 && stepCounts[1] == 480 && stepCounts[2] == 480
                          && maxPosDelta < 1e-3f && maxSpeedDelta < 1e-3f;
                Check(report, "A.framerate_independence_30_60_144", ok,
                    $"steps={stepCounts[0]}/{stepCounts[1]}/{stepCounts[2]} maxPosDelta={maxPosDelta:G4}m maxSpeedDelta={maxSpeedDelta:G4}m/s speed={F(endSpeed[0])}m/s");
            }
            finally
            {
                if (car != null) UnityEngine.Object.DestroyImmediate(car.gameObject);
                if (ground != null) UnityEngine.Object.DestroyImmediate(ground);
                Physics.simulationMode = prevMode;
                Time.fixedDeltaTime = prevDt;
            }
        }

        static void TestCatalogueIntegration(TestReport report)
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameData.Load();
            const float L = 0.2625f;
            int bad = 0;
            string first = "";
            float minPi = float.MaxValue, maxPi = float.MinValue;
            foreach (var c in GameData.Cars)
            {
                var cfg = VehicleSimCarAdapter.Build(c, new Tuning(), 0.33f, 2.6f, 1.56f, L, out var m);
                float expectedMass = c.mass * L * L * L;
                float pi = VehicleSimPerformanceIndex.Compute(m);
                bool ok = cfg != null && cfg.massKg > 0f && cfg.springStiffness > 0f && cfg.wheelInertia > 0f
                          && Mathf.Abs(cfg.massKg - expectedMass) / Mathf.Max(1f, expectedMass) < 0.02f
                          && cfg.wheelbaseM > 0.1f && cfg.maxTravelM > 0.01f
                          && cfg.gearRatios != null && cfg.gearRatios.Length >= 2
                          && cfg.peakTorqueNm > 0f && cfg.clutchMaxTorque > cfg.peakTorqueNm
                          && cfg.peakTorqueRpm > cfg.idleRpm && cfg.peakPowerRpm > cfg.peakTorqueRpm && cfg.redlineRpm > cfg.peakPowerRpm
                          && cfg.mu0 > 0.5f && cfg.mu0 < 1.6f && cfg.escMaxBrakeTorqueNm > 0f
                          && Mathf.Abs(cfg.worldScale - L) < 1e-4f && m.powerHp > 10f && m.massKg > 100f
                          && pi >= 0f && pi <= 1000f;
                if (!ok) { bad++; if (first.Length == 0) first = c.id; }
                minPi = Mathf.Min(minPi, pi); maxPi = Mathf.Max(maxPi, pi);
            }

            BuiltCar built = null;
            bool factoryOk = false;
            bool bodyOk = false;
            try
            {
                built = CarVisualFactory.Build(GameData.ById("trueno"), "", true, new Tuning());
                var ctrl = built != null ? built.Controller : null;
                var body = ctrl != null ? ctrl.GetComponent<VehicleSimBody>() : null;
                factoryOk = ctrl != null && built.Root != null
                            && built.Root.GetComponentsInChildren<WheelCollider>(true).Length == 0
                            && ctrl.SimConfig != null && ctrl.SimConfig.massKg > 0f
                            && ctrl.PerformanceIndex > 0f && ctrl.wheelRadiusM > 0.01f;
                bodyOk = body != null && body.DrivetrainSubsystem != null && body.TiresSubsystem != null
                         && body.RewindSubsystem != null && body.AssistsSubsystem != null && body.autoStep == false;
            }
            finally
            {
                if (built != null && built.Root != null)
                {
                    if (Application.isPlaying) built.Dispose();
                    else UnityEngine.Object.DestroyImmediate(built.Root);
                }
            }

            bool okAll = bad == 0 && factoryOk && bodyOk;
            Check(report, "B.catalogue_adapter_and_factory_integration", okAll,
                $"cars={GameData.Cars.Length} bad={bad}{(first.Length > 0 ? " first=" + first : "")} PI={F(minPi)}-{F(maxPi)} " +
                $"factoryOk={factoryOk} bodyOk={bodyOk}");
        }

        static void TestGameFacadeDrive(TestReport report)
        {
            var prevMode = Physics.simulationMode;
            var prevDt = Time.fixedDeltaTime;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject ground = null;
            BuiltCar built = null;
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                const float dt = 1f / 240f;
                ground = new GameObject("TestGround") { tag = "SurfaceDry" };
                var groundCol = ground.AddComponent<BoxCollider>();
                groundCol.center = new Vector3(0f, -0.5f, 1000f);
                groundCol.size = new Vector3(200f, 1f, 3000f);

                GameData.Load();
                built = CarVisualFactory.Build(GameData.ById("coupe"), "", true, new Tuning());
                var ctrl = built.Controller;
                built.Root.transform.position = new Vector3(0f, 0.06f, 0f);
                built.Root.transform.rotation = Quaternion.identity;
                ctrl.ControlsEnabled = true;
                ctrl.ResetRaceState();
                var input = built.Root.GetComponent<VehicleInput>();
                input.driveTestScripted = true;
                input.driveTestThrottle = 0f;
                input.driveTestSteerRaw = 0f;
                input.driveTestFrontBrake = false;
                input.driveTestHandbrake = false;
                for (int s = 0; s < 60; s++)
                {
                    input.SendMessage("Update");
                    ctrl.StepSimulation(dt);
                    Physics.Simulate(dt);
                }

                // Straight acceleration.
                input.driveTestThrottle = 1f;
                for (int s = 0; s < 480; s++)
                {
                    input.SendMessage("Update");
                    ctrl.StepSimulation(dt);
                    Physics.Simulate(dt);
                }
                float speedAfter = ctrl.SpeedMs;
                bool grounded = ctrl.WheelGrounded[0] && ctrl.WheelGrounded[1] && ctrl.WheelGrounded[2] && ctrl.WheelGrounded[3];
                bool finite = !float.IsNaN(ctrl.transform.position.y) && !float.IsNaN(ctrl.Rb.linearVelocity.z)
                              && ctrl.SimConfig != null && ctrl.PerformanceIndex > 0f;
                bool straightOk = speedAfter > 3.5f && grounded && finite;

                // Steer right: positive yaw rate.
                input.driveTestThrottle = 0.4f;
                input.driveTestSteerRaw = 0.7f;
                for (int s = 0; s < 144; s++)
                {
                    input.SendMessage("Update");
                    ctrl.StepSimulation(dt);
                    Physics.Simulate(dt);
                }
                float yawRight = ctrl.Rb.angularVelocity.y;
                bool steerOk = yawRight > 0.15f;

                // Brake to a stop, then hold S to select reverse.
                input.driveTestThrottle = 0f;
                input.driveTestSteerRaw = 0f;
                input.driveTestFrontBrake = true;
                bool sawReverse = false;
                float reverseSpeed = 0f;
                for (int s = 0; s < 1200; s++)
                {
                    input.SendMessage("Update");
                    ctrl.StepSimulation(dt);
                    Physics.Simulate(dt);
                    if (ctrl.IsReversing && ctrl.GearIndex == -1)
                    {
                        float vz = Vector3.Dot(ctrl.Rb.linearVelocity, ctrl.transform.forward);
                        if (vz < -0.5f) { sawReverse = true; reverseSpeed = vz; break; }
                    }
                }
                bool reverseOk = sawReverse && reverseSpeed < -0.5f && ctrl.GearIndex == -1;

                bool ok = straightOk && steerOk && reverseOk;
                Check(report, "C.game_facade_drive_steer_brake_reverse", ok,
                    $"straightOk={straightOk} speed={F(speedAfter)}m/s grounded={grounded} yawRight={F(yawRight)}rad/s " +
                    $"reverseOk={reverseOk} reverseSpeed={F(reverseSpeed)}m/s gear={ctrl.GearIndex}");
            }
            finally
            {
                if (built != null && built.Root != null)
                {
                    if (Application.isPlaying) built.Dispose();
                    else UnityEngine.Object.DestroyImmediate(built.Root);
                }
                if (ground != null) UnityEngine.Object.DestroyImmediate(ground);
                Physics.simulationMode = prevMode;
                Time.fixedDeltaTime = prevDt;
            }
        }

        static void RunGuarded(TestReport report, string name, Action<TestReport> test)
        {
            try { test(report); }
            catch (Exception e) { Check(report, name, false, $"unexpected {e.GetType().Name}: {e.Message}"); }
        }

        static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        static void Check(TestReport report, string name, bool ok, string detail)
        {
            if (ok) { report.Pass++; Debug.Log($"VEHICLESIM PASS {name}: {detail}"); }
            else { report.Fail++; Debug.Log($"VEHICLESIM FAIL {name}: {detail}"); }
        }
    }
}
