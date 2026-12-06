using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuUtilities;
using BepuUtilities.Memory;
using NAudio;
using System.Numerics;

namespace EggTimer;

internal sealed class MainForm : Form
{
    private const int ChunkSize = 840;
    private const int ChunkRadius = 2;
    private const int WorldGridSquareSize = 80;
    private const int SnailRegionSquares = 8;
    private const float SnailRegionSize = WorldGridSquareSize * SnailRegionSquares;
    private const float SnailSpeed = 12;
    private const int TowerActivationRadiusSquares = 10;
    private const float TowerActivationRadius = WorldGridSquareSize * TowerActivationRadiusSquares;
    private const float CameraDistance = 620;
    private const float CameraHeight = 230;
    private const float LookAhead = 95;
    private const float FocalLength = 700;
    private const float NearPlane = 90;
    private const float PhysicsStep = 1f / 60f;
    private const int StartingHitPoints = 1000;
    private const int ArrowDamage = 100;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    private readonly HashSet<Keys> _heldKeys = [];
    private readonly List<Block> _blocks = [];
    private readonly List<Friend> _friends = [];
    private readonly List<Arrow> _arrows = [];
    private readonly List<Snail> _snails = [];
    private readonly Dictionary<(int X, int Y), List<Block>> _chunks = [];
    private readonly Dictionary<(int X, int Y), Snail> _snailRegions = [];
    private readonly HashSet<(int X, int Y)> _loadedChunks = [];
    private readonly Dictionary<Block, BodyHandle> _dynamicBodies = [];
    private readonly Dictionary<Block, StaticHandle> _staticBodies = [];
    private readonly Dictionary<(float Width, float Height, float Depth), TypedIndex> _boxShapes = [];
    private readonly BufferPool _bufferPool = new();
    private readonly ThreadDispatcher _threadDispatcher = new(
        Math.Max(1, Math.Min(4, Environment.ProcessorCount - 1)));
    private GameAudio? _audio;
    private Simulation _simulation = null!;
    private BodyHandle _playerBody;
    private TypedIndex _arrowShape;
    private float _physicsAccumulator;
    private PointF _player = new(ChunkSize / 2, ChunkSize / 2 + 280);
    private PointF _facing = new(0, -1);
    private int _currentChunkX = int.MinValue;
    private int _currentChunkY = int.MinValue;
    private string _message = "A quiet little world, waiting to be rearranged.";
    private float _messageTime = 5;
    private float _animationTime;
    private float _hitFlash;
    private int _hitPoints = StartingHitPoints;
    private PointF _playerVelocity;
    private DateTime _lastTick = DateTime.UtcNow;

    private static readonly Color[] BlockColors =
    [
        Color.FromArgb(239, 177, 166),
        Color.FromArgb(244, 211, 144),
        Color.FromArgb(176, 207, 183),
        Color.FromArgb(168, 199, 222),
        Color.FromArgb(204, 184, 218),
        Color.FromArgb(240, 218, 185)
    ];
    private static readonly Font HudTitleFont = new("Segoe UI Semibold", 12F);

    public MainForm()
    {
        Text = "Little Blocks, Big Feelings";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1100, 720);
        MinimumSize = new Size(720, 520);
        BackColor = Color.FromArgb(248, 244, 235);
        Font = new Font("Segoe UI", 10F);
        DoubleBuffered = true;
        KeyPreview = true;

        InitializePhysics();
        BuildWorld();
        try
        {
            _audio = new GameAudio();
        }
        catch (MmException exception)
        {
            MessageBox.Show(this,
                $"Audio could not be started: {exception.Message}\nThe game will continue without sound.",
                "Audio unavailable",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        _timer.Tick += (_, _) => UpdateGame();
        _timer.Start();
        KeyDown += HandleKeyDown;
        KeyUp += (_, e) => _heldKeys.Remove(e.KeyCode);
        Deactivate += (_, _) => _heldKeys.Clear();
        FormClosed += (_, _) =>
        {
            _timer.Stop();
            _simulation.Dispose();
            _threadDispatcher.Dispose();
            _bufferPool.Clear();
            _audio?.Dispose();
        };
    }

    protected override bool IsInputKey(Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        return key is Keys.W or Keys.A or Keys.S or Keys.D || base.IsInputKey(keyData);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var graphics = e.Graphics;
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;

        DrawWorldFloor(graphics);
        DrawScene(graphics);
        DrawHud(graphics);
    }

    private void InitializePhysics()
    {
        _simulation = Simulation.Create(
            _bufferPool,
            new GameNarrowPhaseCallbacks(),
            new GamePoseIntegratorCallbacks(new Vector3(0, -500, 0)),
            new SolveDescription(8, 1));

        var groundShape = _simulation.Shapes.Add(new Box(100000, 10, 100000));
        _simulation.Statics.Add(new StaticDescription(new Vector3(0, -5, 0), groundShape));

        var playerShape = new Box(26, 42, 26);
        var playerShapeIndex = _simulation.Shapes.Add(playerShape);
        var playerInertia = playerShape.ComputeInertia(4);
        playerInertia.InverseInertiaTensor = default;
        _playerBody = _simulation.Bodies.Add(BodyDescription.CreateDynamic(
            new Vector3(_player.X, 21, _player.Y), playerInertia, playerShapeIndex, 0.01f));

        _arrowShape = _simulation.Shapes.Add(new Sphere(3));
    }

    private void BuildWorld()
    {
        EnsureWorldChunks();
        _friends.Add(new Friend("Mallow", "helper", new PointF(_player.X + 55, _player.Y + 35), Color.FromArgb(245, 184, 171)));
        _friends.Add(new Friend("Moss", "helper", new PointF(_player.X - 95, _player.Y + 80), Color.FromArgb(180, 207, 174)));
        _friends.Add(new Friend("Pip", "shy", new PointF(_player.X + 160, _player.Y + 115), Color.FromArgb(175, 202, 226)));
        _friends.Add(new Friend("Bramble", "grumpy", new PointF(_player.X - 190, _player.Y - 65), Color.FromArgb(191, 207, 164)));
        _friends.Add(new Friend("Dewdrop", "curious", new PointF(_player.X + 120, _player.Y - 170), Color.FromArgb(212, 184, 219)));
    }

    private void EnsureWorldChunks()
    {
        var chunkX = (int)MathF.Floor(_player.X / ChunkSize);
        var chunkY = (int)MathF.Floor(_player.Y / ChunkSize);
        if (chunkX == _currentChunkX && chunkY == _currentChunkY)
        {
            return;
        }

        var desired = new HashSet<(int X, int Y)>();
        for (var x = chunkX - ChunkRadius; x <= chunkX + ChunkRadius; x++)
        {
            for (var y = chunkY - ChunkRadius; y <= chunkY + ChunkRadius; y++)
            {
                var key = (x, y);
                desired.Add(key);
                if (!_chunks.TryGetValue(key, out var chunk))
                {
                    chunk = GenerateChunk(x, y);
                    _chunks.Add(key, chunk);
                }
                if (_loadedChunks.Add(key))
                {
                    foreach (var block in chunk)
                    {
                        if (!_blocks.Contains(block))
                        {
                            _blocks.Add(block);
                            AddBlockPhysics(block);
                        }
                    }
                }
            }
        }

        foreach (var key in _loadedChunks.Where(key => !desired.Contains(key)).ToArray())
        {
            foreach (var block in _chunks[key])
            {
                if (_blocks.Remove(block))
                {
                    RemoveBlockPhysics(block);
                }
            }
            _loadedChunks.Remove(key);
        }
        _currentChunkX = chunkX;
        _currentChunkY = chunkY;
        EnsureSnailRegions(chunkX, chunkY);
    }

    private void EnsureSnailRegions(int chunkX, int chunkY)
    {
        var minWorldX = (chunkX - ChunkRadius) * ChunkSize;
        var minWorldY = (chunkY - ChunkRadius) * ChunkSize;
        var maxWorldX = (chunkX + ChunkRadius + 1) * ChunkSize;
        var maxWorldY = (chunkY + ChunkRadius + 1) * ChunkSize;
        var minRegionX = (int)MathF.Floor(minWorldX / SnailRegionSize);
        var minRegionY = (int)MathF.Floor(minWorldY / SnailRegionSize);
        var maxRegionX = (int)MathF.Ceiling(maxWorldX / SnailRegionSize) - 1;
        var maxRegionY = (int)MathF.Ceiling(maxWorldY / SnailRegionSize) - 1;
        var desired = new HashSet<(int X, int Y)>();

        for (var x = minRegionX; x <= maxRegionX; x++)
        {
            for (var y = minRegionY; y <= maxRegionY; y++)
            {
                var key = (x, y);
                desired.Add(key);
                if (!_snailRegions.ContainsKey(key))
                {
                    _snailRegions.Add(key, CreateSnail(x, y));
                }
            }
        }

        foreach (var key in _snailRegions.Keys.Where(key => !desired.Contains(key)).ToArray())
        {
            _snailRegions.Remove(key);
        }

        _snails.Clear();
        _snails.AddRange(_snailRegions.Values);
    }

    private static Snail CreateSnail(int regionX, int regionY)
    {
        var seed = unchecked(regionX * 73856093 ^ regionY * 19349663 ^ 0x2F6E2B1);
        var random = new Random(seed);
        var minX = regionX * SnailRegionSize + 28;
        var minY = regionY * SnailRegionSize + 28;
        var maxX = (regionX + 1) * SnailRegionSize - 28;
        var maxY = (regionY + 1) * SnailRegionSize - 28;
        var shellColor = random.Next(3) switch
        {
            0 => Color.FromArgb(190, 126, 91),
            1 => Color.FromArgb(206, 154, 104),
            _ => Color.FromArgb(156, 112, 137)
        };
        return new Snail(regionX, regionY, minX, minY, maxX, maxY, shellColor, seed);
    }

    private TypedIndex GetBoxShape(float width, float height, float depth)
    {
        var key = (width, height, depth);
        if (!_boxShapes.TryGetValue(key, out var shape))
        {
            shape = _simulation.Shapes.Add(new Box(width, height, depth));
            _boxShapes.Add(key, shape);
        }
        return shape;
    }

    private void AddBlockPhysics(Block block)
    {
        var height = block.Levels * 20f;
        var shape = GetBoxShape(block.Width, height, block.Height);
        var position = new Vector3(block.X, block.Elevation + height / 2, block.Y);
        if (block.Movable)
        {
            var box = new Box(block.Width, height, block.Height);
            var handle = _simulation.Bodies.Add(BodyDescription.CreateDynamic(
                position, box.ComputeInertia(1.2f), shape, 0.01f));
            _simulation.Bodies[handle].Velocity.Linear =
                new Vector3(block.VelocityX, block.VelocityElevation, block.VelocityY);
            _dynamicBodies.Add(block, handle);
        }
        else
        {
            var handle = _simulation.Statics.Add(new StaticDescription(position, shape));
            _staticBodies.Add(block, handle);
        }
    }

    private void RemoveBlockPhysics(Block block)
    {
        if (_dynamicBodies.Remove(block, out var bodyHandle))
        {
            _simulation.Bodies.Remove(bodyHandle);
        }
        if (_staticBodies.Remove(block, out var staticHandle))
        {
            _simulation.Statics.Remove(staticHandle);
        }
    }

    private struct GameNarrowPhaseCallbacks : INarrowPhaseCallbacks
    {
        public void Initialize(Simulation simulation) { }

        public bool AllowContactGeneration(
            int workerIndex,
            CollidableReference a,
            CollidableReference b,
            ref float speculativeMargin) => true;

        public bool AllowContactGeneration(
            int workerIndex,
            CollidablePair pair,
            int childIndexA,
            int childIndexB) => true;

        public bool ConfigureContactManifold<TManifold>(
            int workerIndex,
            CollidablePair pair,
            ref TManifold manifold,
            out PairMaterialProperties pairMaterial)
            where TManifold : unmanaged, IContactManifold<TManifold>
        {
            pairMaterial = new PairMaterialProperties(1.2f, 2, new SpringSettings(30, 1));
            return true;
        }

        public bool ConfigureContactManifold(
            int workerIndex,
            CollidablePair pair,
            int childIndexA,
            int childIndexB,
            ref ConvexContactManifold manifold) => true;

        public void Dispose() { }
    }

    private struct GamePoseIntegratorCallbacks(Vector3 gravity) : IPoseIntegratorCallbacks
    {
        private readonly Vector3 _gravity = gravity;

        public AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;
        public bool AllowSubstepsForUnconstrainedBodies => false;
        public bool IntegrateVelocityForKinematics => false;

        public void Initialize(Simulation simulation) { }
        public void PrepareForIntegration(float dt) { }

        public void IntegrateVelocity(
            Vector<int> bodyIndices,
            Vector3Wide position,
            QuaternionWide orientation,
            BodyInertiaWide localInertia,
            Vector<int> integrationMask,
            int workerIndex,
            Vector<float> dt,
            ref BodyVelocityWide velocity)
        {
            velocity.Linear.X += new Vector<float>(_gravity.X) * dt;
            velocity.Linear.Y += new Vector<float>(_gravity.Y) * dt;
            velocity.Linear.Z += new Vector<float>(_gravity.Z) * dt;
        }
    }

    private void SetPlayerPhysicsVelocity(int walk)
    {
        var player = _simulation.Bodies[_playerBody];
        if (walk != 0)
        {
            player.Awake = true;
        }
        var verticalVelocity = player.Velocity.Linear.Y;
        player.Velocity.Linear = new Vector3(
            _facing.X * walk * 210,
            verticalVelocity,
            _facing.Y * walk * 210);
    }

    private void StepPhysics(float elapsed)
    {
        _physicsAccumulator += elapsed;
        while (_physicsAccumulator >= PhysicsStep)
        {
            _simulation.Timestep(PhysicsStep, _threadDispatcher);
            _physicsAccumulator -= PhysicsStep;
        }

        var player = _simulation.Bodies[_playerBody];
        var playerPosition = player.Pose.Position;
        _player = new PointF(playerPosition.X, playerPosition.Z);
        _playerVelocity = new PointF(player.Velocity.Linear.X, player.Velocity.Linear.Z);

        foreach (var (block, handle) in _dynamicBodies)
        {
            var body = _simulation.Bodies[handle];
            var position = body.Pose.Position;
            var velocity = body.Velocity.Linear;
            block.X = position.X;
            block.Y = position.Z;
            block.Elevation = Math.Max(0, position.Y - block.Levels * 10f);
            block.VelocityX = velocity.X;
            block.VelocityY = velocity.Z;
            block.VelocityElevation = velocity.Y;
        }

        foreach (var arrow in _arrows)
        {
            var body = _simulation.Bodies[arrow.BodyHandle];
            var position = body.Pose.Position;
            var velocity = body.Velocity.Linear;
            arrow.X = position.X;
            arrow.Y = position.Z;
            arrow.Z = position.Y;
            arrow.VelocityX = velocity.X;
            arrow.VelocityY = velocity.Z;
            arrow.VelocityZ = velocity.Y;
        }
    }

    private List<Block> GenerateChunk(int chunkX, int chunkY)
    {
        var seed = unchecked(chunkX * 73856093 ^ chunkY * 19349663 ^ 0x51ED270B);
        var random = new Random(seed);
        var blocks = new List<Block>();
        var centerX = (chunkX + 0.5f) * ChunkSize + random.Next(-55, 56);
        var centerY = (chunkY + 0.5f) * ChunkSize + random.Next(-55, 56);
        var color = random.Next(BlockColors.Length);

        if (random.Next(100) < 38)
        {
            BuildCastle(blocks, chunkX, chunkY, centerX, centerY, color);
        }
        else
        {
            BuildHouse(blocks, chunkX, chunkY, centerX, centerY, color);
        }

        var towerPositions = new List<PointF>();
        var towerCount = random.Next(100) < 18 ? 2 : 1;
        for (var index = 0; index < towerCount; index++)
        {
            var angle = (float)(random.NextDouble() * Math.PI * 2);
            var distance = random.Next(335, 396);
            var towerX = centerX + MathF.Cos(angle) * distance;
            var towerY = centerY + MathF.Sin(angle) * distance;
            var tower = new Block(towerX, towerY, 62, 62, BlockShape.Tower, random.Next(15, 30),
                random.Next(BlockColors.Length), false, chunkX, chunkY, 0)
            {
                ShotTimer = (float)random.NextDouble() * 3.5f
            };
            blocks.Add(tower);
            towerPositions.Add(new PointF(towerX, towerY));
        }

        for (var index = 0; index < 7; index++)
        {
            var angle = 0f;
            var distance = 0f;
            var x = centerX;
            var y = centerY;
            for (var attempt = 0; attempt < 8; attempt++)
            {
                angle = (float)(random.NextDouble() * Math.PI * 2);
                distance = random.Next(245, 360);
                x = centerX + MathF.Cos(angle) * distance;
                y = centerY + MathF.Sin(angle) * distance;
                if (Distance(new PointF(x, y), new PointF(centerX, centerY)) > 230 &&
                    towerPositions.All(tower => Distance(tower, new PointF(x, y)) > 100))
                {
                    break;
                }
            }
            AddStack(blocks, chunkX, chunkY, x, y, random.Next(34, 66), random.Next(34, 66),
                random.Next(2) == 0 ? BlockShape.Cube : BlockShape.Cylinder, random.Next(1, 3),
                random.Next(BlockColors.Length), true);
        }
        return blocks;
    }

    private static void BuildHouse(List<Block> blocks, int chunkX, int chunkY, float x, float y, int color)
    {
        AddStack(blocks, chunkX, chunkY, x, y - 112, 250, 42, BlockShape.Beam, 3, color);
        AddStack(blocks, chunkX, chunkY, x - 104, y, 42, 180, BlockShape.Beam, 3, (color + 1) % BlockColors.Length);
        AddStack(blocks, chunkX, chunkY, x + 104, y, 42, 180, BlockShape.Beam, 3, (color + 1) % BlockColors.Length);
        AddStack(blocks, chunkX, chunkY, x - 79, y + 112, 92, 42, BlockShape.Beam, 3, color);
        AddStack(blocks, chunkX, chunkY, x + 79, y + 112, 92, 42, BlockShape.Beam, 3, color);

        AddStack(blocks, chunkX, chunkY, x, y + 112, 66, 42, BlockShape.Beam, 2,
            (color + 2) % BlockColors.Length, false, 60);
        AddStack(blocks, chunkX, chunkY, x, y - 45, 205, 56, BlockShape.Beam, 1,
            (color + 3) % BlockColors.Length, false, 60);
        AddStack(blocks, chunkX, chunkY, x, y + 26, 205, 56, BlockShape.Beam, 1,
            (color + 3) % BlockColors.Length, false, 60);
        AddStack(blocks, chunkX, chunkY, x, y - 10, 112, 48, BlockShape.Beam, 1,
            (color + 4) % BlockColors.Length, false, 80);

        AddStack(blocks, chunkX, chunkY, x - 145, y + 155, 44, 44, BlockShape.Cube, 2,
            (color + 5) % BlockColors.Length, true);
        AddStack(blocks, chunkX, chunkY, x + 145, y + 155, 44, 44, BlockShape.Cylinder, 2,
            (color + 2) % BlockColors.Length, true);
    }

    private static void BuildCastle(List<Block> blocks, int chunkX, int chunkY, float x, float y, int color)
    {
        AddStack(blocks, chunkX, chunkY, x, y - 150, 330, 42, BlockShape.Beam, 4, color);
        AddStack(blocks, chunkX, chunkY, x - 145, y, 42, 260, BlockShape.Beam, 4, (color + 1) % BlockColors.Length);
        AddStack(blocks, chunkX, chunkY, x + 145, y, 42, 260, BlockShape.Beam, 4, (color + 1) % BlockColors.Length);
        AddStack(blocks, chunkX, chunkY, x - 103, y + 150, 112, 42, BlockShape.Beam, 4, color);
        AddStack(blocks, chunkX, chunkY, x + 103, y + 150, 112, 42, BlockShape.Beam, 4, color);
        AddStack(blocks, chunkX, chunkY, x, y + 150, 100, 42, BlockShape.Beam, 3,
            (color + 2) % BlockColors.Length, false, 80);

        foreach (var sideX in new[] { -145, 145 })
        {
            foreach (var sideY in new[] { -150, 150 })
            {
                AddStack(blocks, chunkX, chunkY, x + sideX, y + sideY, 76, 76, BlockShape.Cylinder, 6,
                    (color + 3) % BlockColors.Length);
                AddStack(blocks, chunkX, chunkY, x + sideX, y + sideY, 90, 90, BlockShape.Cube, 1,
                    (color + 4) % BlockColors.Length, false, 120);
            }
        }

        for (var offset = -105; offset <= 105; offset += 70)
        {
            AddStack(blocks, chunkX, chunkY, x + offset, y - 150, 38, 38, BlockShape.Cube, 2,
                (color + 5) % BlockColors.Length, false, 80);
            if (Math.Abs(offset) > 40)
            {
                AddStack(blocks, chunkX, chunkY, x + offset, y + 150, 38, 38, BlockShape.Cube, 2,
                    (color + 5) % BlockColors.Length, false, 80);
            }
        }
    }

    private static void AddStack(
        List<Block> blocks,
        int chunkX,
        int chunkY,
        float x,
        float y,
        float width,
        float depth,
        BlockShape shape,
        int levels,
        int colorIndex,
        bool movable = false,
        float elevation = 0)
    {
        blocks.Add(new Block(x, y, width, depth, shape, levels, colorIndex, movable, chunkX, chunkY, elevation));
    }

    private void UpdateGame()
    {
        var now = DateTime.UtcNow;
        var elapsed = Math.Clamp((float)(now - _lastTick).TotalSeconds, 0, 0.05f);
        _lastTick = now;
        _animationTime += elapsed;

        var turn = (IsHeld(Keys.D) ? 1 : 0) - (IsHeld(Keys.A) ? 1 : 0);
        if (turn != 0)
        {
            var angle = turn * 1.05f * elapsed;
            var cosine = MathF.Cos(angle);
            var sine = MathF.Sin(angle);
            _facing = new PointF(
                _facing.X * cosine - _facing.Y * sine,
                _facing.X * sine + _facing.Y * cosine);
        }

        var walk = (IsHeld(Keys.W) ? 1 : 0) - (IsHeld(Keys.S) ? 1 : 0);
        SetPlayerPhysicsVelocity(walk);
        StepPhysics(elapsed);
        TryToppleTowers(walk);
        RelocateMovedBlocks();
        EnsureWorldChunks();
        UpdateTowers(elapsed);
        UpdateArrows(elapsed);
        _hitFlash = Math.Max(0, _hitFlash - elapsed);
        UpdateSnails(elapsed);
        UpdateFollowers(elapsed);
        if (_messageTime > 0)
        {
            _messageTime -= elapsed;
        }
        Invalidate();
    }

    private void UpdateSnails(float elapsed)
    {
        foreach (var snail in _snails)
        {
            var deltaX = snail.TargetX - snail.X;
            var deltaY = snail.TargetY - snail.Y;
            var distance = MathF.Sqrt(deltaX * deltaX + deltaY * deltaY);
            if (distance < 0.1f)
            {
                snail.ChooseTarget();
                continue;
            }

            var travel = Math.Min(distance, SnailSpeed * elapsed);
            snail.X += deltaX / distance * travel;
            snail.Y += deltaY / distance * travel;
            if (travel >= distance)
            {
                snail.ChooseTarget();
            }
        }
    }

    private void TryToppleTowers(int walk)
    {
        if (walk == 0)
        {
            return;
        }

        var impactX = _facing.X * Math.Sign(walk);
        var impactY = _facing.Y * Math.Sign(walk);
        foreach (var tower in _blocks.Where(block => block.Shape == BlockShape.Tower).ToArray())
        {
            var deltaX = tower.X - _player.X;
            var deltaY = tower.Y - _player.Y;
            var distance = MathF.Sqrt(deltaX * deltaX + deltaY * deltaY);
            if (distance > (tower.Width + 26) / 2 + 4 ||
                distance == 0 ||
                (deltaX * impactX + deltaY * impactY) / distance < 0.65f)
            {
                continue;
            }

            CollapseTower(tower, impactX, impactY);
            break;
        }
    }

    private void CollapseTower(Block tower, float impactX, float impactY)
    {
        var chunkKey = (tower.ChunkX, tower.ChunkY);
        RemoveBlockPhysics(tower);
        _blocks.Remove(tower);
        var chunk = _chunks[chunkKey];
        chunk.Remove(tower);

        var debris = new List<Block>();
        for (var level = 0; level < tower.Levels; level++)
        {
            debris.Add(new Block(
                tower.X, tower.Y, tower.Width, tower.Height, BlockShape.Cylinder, 1,
                tower.ColorIndex, true, tower.ChunkX, tower.ChunkY, level * 20f));
        }

        var deckHeight = tower.Levels * 20f;
        debris.Add(new Block(
            tower.X, tower.Y, tower.Width + 22, tower.Height + 22, BlockShape.Beam, 1,
            tower.ColorIndex, true, tower.ChunkX, tower.ChunkY, deckHeight));
        foreach (var xOffset in new[] { -tower.Width / 2f, tower.Width / 2f })
        {
            foreach (var yOffset in new[] { -tower.Height / 2f, tower.Height / 2f })
            {
                debris.Add(new Block(
                    tower.X + xOffset, tower.Y + yOffset, 18, 18, BlockShape.Cube, 1,
                    tower.ColorIndex, true, tower.ChunkX, tower.ChunkY, deckHeight + 14));
            }
        }
        debris.Add(new Block(
            tower.X, tower.Y, 30, 18, BlockShape.Cube, 1,
            tower.ColorIndex, true, tower.ChunkX, tower.ChunkY, deckHeight + 14));

        for (var index = 0; index < debris.Count; index++)
        {
            var block = debris[index];
            var heightRatio = index / (float)Math.Max(1, debris.Count - 1);
            var angle = index * 2.39996f + tower.X * 0.013f + tower.Y * 0.017f;
            var scatter = 20 + heightRatio * 35;
            var force = 35 + heightRatio * 110;
            block.VelocityX = impactX * force + MathF.Cos(angle) * scatter;
            block.VelocityY = impactY * force + MathF.Sin(angle) * scatter;
            block.VelocityElevation = 8 + heightRatio * 55;
            chunk.Add(block);
            _blocks.Add(block);
            AddBlockPhysics(block);
        }

        Say("The tower tumbles into a shower of blocks!");
        _audio?.PlayEffect(GameSoundEffect.TowerCollapse);
    }

    private void UpdateTowers(float elapsed)
    {
        foreach (var tower in _blocks.Where(block => block.Shape == BlockShape.Tower))
        {
            if (Distance(new PointF(tower.X, tower.Y), _player) > TowerActivationRadius)
            {
                continue;
            }

            tower.ShotTimer -= elapsed;
            if (tower.ShotTimer <= 0)
            {
                FireArrow(tower);
                tower.ShotTimer = 4.2f;
            }
        }
    }

    private void FireArrow(Block tower)
    {
        var distance = Distance(new PointF(tower.X, tower.Y), _player);
        var flightTime = Math.Clamp(distance / 360f, 0.8f, 2.5f);
        var target = new PointF(
            _player.X + _playerVelocity.X * flightTime * 0.8f,
            _player.Y + _playerVelocity.Y * flightTime * 0.8f);
        var velocityX = (target.X - tower.X) / flightTime;
        var velocityY = (target.Y - tower.Y) / flightTime;
        var startHeight = tower.Levels * 20f + 24;
        var targetHeight = 24f;
        var velocityZ = (targetHeight - startHeight + 0.5f * 500 * flightTime * flightTime) / flightTime;
        var arrowInertia = new Sphere(3).ComputeInertia(0.1f);
        var handle = _simulation.Bodies.Add(BodyDescription.CreateDynamic(
            new Vector3(tower.X, startHeight, tower.Y), arrowInertia, _arrowShape, 0.01f));
        _simulation.Bodies[handle].Velocity.Linear = new Vector3(velocityX, velocityZ, velocityY);
        _arrows.Add(new Arrow(tower.X, tower.Y, startHeight, velocityX, velocityY, velocityZ, handle));
        _audio?.PlayEffect(GameSoundEffect.ArrowLaunch);
    }

    private void UpdateArrows(float elapsed)
    {
        for (var index = _arrows.Count - 1; index >= 0; index--)
        {
            var arrow = _arrows[index];
            arrow.Age += elapsed;

            if (arrow.Age > 0.1f && arrow.Z is >= -8 and <= 48 &&
                Distance(new PointF(arrow.X, arrow.Y), _player) < 30)
            {
                _hitPoints = Math.Max(0, _hitPoints - ArrowDamage);
                _hitFlash = 0.24f;
                _audio?.PlayEffect(GameSoundEffect.PlayerImpact);
                RemoveArrow(arrow, index);
            }
            else if (arrow.Z < 0 || arrow.Age > 4)
            {
                RemoveArrow(arrow, index);
            }
        }
    }

    private void RemoveArrow(Arrow arrow, int index)
    {
        _simulation.Bodies.Remove(arrow.BodyHandle);
        _arrows.RemoveAt(index);
    }

    private bool IsHeld(Keys key) => _heldKeys.Contains(key);

    private void RelocateMovedBlocks()
    {
        foreach (var block in _blocks.Where(block => block.Movable).ToArray())
        {
            var chunkX = (int)MathF.Floor(block.X / ChunkSize);
            var chunkY = (int)MathF.Floor(block.Y / ChunkSize);
            if (chunkX == block.ChunkX && chunkY == block.ChunkY)
            {
                continue;
            }

            var destinationKey = (chunkX, chunkY);
            if (!_chunks.TryGetValue(destinationKey, out var destination))
            {
                destination = GenerateChunk(chunkX, chunkY);
                _chunks.Add(destinationKey, destination);
            }
            if (_chunks.TryGetValue((block.ChunkX, block.ChunkY), out var source))
            {
                source.Remove(block);
            }
            destination.Add(block);
            block.ChunkX = chunkX;
            block.ChunkY = chunkY;
        }
    }

    private void UpdateFollowers(float elapsed)
    {
        var followers = _friends.Where(friend => friend.Following).ToArray();
        for (var index = 0; index < followers.Length; index++)
        {
            var side = index % 2 == 0 ? -1 : 1;
            var target = new PointF(
                _player.X - _facing.X * (55 + index * 16) - _facing.Y * side * 38,
                _player.Y - _facing.Y * (55 + index * 16) + _facing.X * side * 38);
            var friend = followers[index];
            var amount = Math.Min(1, elapsed * 3.2f);
            friend.X += (target.X - friend.X) * amount;
            friend.Y += (target.Y - friend.Y) * amount;
        }
    }

    private void HandleKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode is Keys.W or Keys.A or Keys.S or Keys.D)
        {
            _heldKeys.Add(e.KeyCode);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.E && _heldKeys.Add(Keys.E))
        {
            Interact();
            e.Handled = true;
        }
    }

    private void Interact()
    {
        var nearest = _friends
            .Where(friend => !friend.Following)
            .OrderBy(friend => Distance(_player, new PointF(friend.X, friend.Y)))
            .FirstOrDefault();
        if (nearest is null || Distance(_player, new PointF(nearest.X, nearest.Y)) > 95)
        {
            Say("No one nearby. Try exploring around the block stacks!");
            return;
        }

        switch (nearest.Attitude)
        {
            case "helper":
                nearest.Following = true;
                Say($"{nearest.Name}: \"I'd love to come along!\"");
                break;
            case "shy":
                Say($"{nearest.Name}: \"Oh! You seem kind. I get nervous around big crowds.\"");
                break;
            case "grumpy":
                Say($"{nearest.Name}: \"Hmph. These blocks were much tidier before you arrived.\"");
                break;
            default:
                Say($"{nearest.Name}: \"What happens if we stack the round ones on top?\"");
                break;
        }
    }

    private void Say(string text)
    {
        _message = text;
        _messageTime = 4;
    }

    private void DrawWorldFloor(Graphics graphics)
    {
        graphics.Clear(Color.FromArgb(183, 199, 190));
        var chunkX = (int)MathF.Floor(_player.X / ChunkSize);
        var chunkY = (int)MathF.Floor(_player.Y / ChunkSize);
        var minX = (chunkX - 4) * ChunkSize;
        var minY = (chunkY - 4) * ChunkSize;
        var maxX = (chunkX + 5) * ChunkSize;
        var maxY = (chunkY + 5) * ChunkSize;
        var floorCorners = ClipToNearPlane(
        [
            ToCameraSpace(minX, minY),
            ToCameraSpace(maxX, minY),
            ToCameraSpace(maxX, maxY),
            ToCameraSpace(minX, maxY)
        ]);
        if (floorCorners.Count >= 3)
        {
            using var floor = new SolidBrush(Color.FromArgb(239, 234, 221));
            graphics.FillPolygon(floor, floorCorners.Select(point => ProjectCameraSpace(point.Lateral, point.Forward)).ToArray());
        }

        using var gridPen = new Pen(Color.FromArgb(100, 196, 189, 171), 1);
        for (var x = minX; x <= maxX; x += WorldGridSquareSize)
        {
            if (TryProjectSegment(x, minY, x, maxY, out var first, out var second))
            {
                graphics.DrawLine(gridPen, first, second);
            }
        }
        for (var y = minY; y <= maxY; y += WorldGridSquareSize)
        {
            if (TryProjectSegment(minX, y, maxX, y, out var first, out var second))
            {
                graphics.DrawLine(gridPen, first, second);
            }
        }
    }

    private List<(float Lateral, float Forward)> ClipToNearPlane(List<(float Lateral, float Forward)> polygon)
    {
        var minimumForward = NearPlane - CameraDistance;
        var clipped = new List<(float Lateral, float Forward)>();
        var previous = polygon[^1];
        var previousInside = previous.Forward >= minimumForward;
        foreach (var current in polygon)
        {
            var currentInside = current.Forward >= minimumForward;
            if (currentInside != previousInside)
            {
                var amount = (minimumForward - previous.Forward) / (current.Forward - previous.Forward);
                clipped.Add((
                    previous.Lateral + (current.Lateral - previous.Lateral) * amount,
                    minimumForward));
            }
            if (currentInside)
            {
                clipped.Add(current);
            }
            previous = current;
            previousInside = currentInside;
        }
        return clipped;
    }

    private bool TryProjectSegment(float x1, float y1, float x2, float y2, out PointF first, out PointF second)
    {
        var start = ToCameraSpace(x1, y1);
        var end = ToCameraSpace(x2, y2);
        var minimumForward = NearPlane - CameraDistance;
        if (start.Forward < minimumForward && end.Forward < minimumForward)
        {
            first = default;
            second = default;
            return false;
        }
        if (start.Forward < minimumForward || end.Forward < minimumForward)
        {
            var amount = (minimumForward - start.Forward) / (end.Forward - start.Forward);
            var clipped = (Lateral: start.Lateral + (end.Lateral - start.Lateral) * amount, Forward: minimumForward);
            if (start.Forward < minimumForward)
            {
                start = clipped;
            }
            else
            {
                end = clipped;
            }
        }
        first = ProjectCameraSpace(start.Lateral, start.Forward);
        second = ProjectCameraSpace(end.Lateral, end.Forward);
        return true;
    }

    private void DrawScene(Graphics graphics)
    {
        var renderItems = new List<(float Forward, Action Draw)>();
        foreach (var block in _blocks)
        {
            var radius = MathF.Sqrt(block.Width * block.Width + block.Height * block.Height) / 2;
            var height = block.Elevation + block.Levels * 20f;
            if (block.Shape == BlockShape.Tower)
            {
                height += 42;
            }
            else if (block.Shape == BlockShape.Arch)
            {
                height = Math.Max(height, 74);
            }

            if (IsVisible(block.X, block.Y, radius, height))
            {
                renderItems.Add((ForwardDistance(block.X, block.Y), () => DrawBlock(graphics, block)));
            }
        }
        foreach (var friend in _friends)
        {
            if (IsVisible(friend.X, friend.Y, 40, 80))
            {
                renderItems.Add((ForwardDistance(friend.X, friend.Y), () => DrawFriend(graphics, friend)));
            }
        }
        foreach (var snail in _snails)
        {
            if (IsVisible(snail.X, snail.Y, 24, 35))
            {
                renderItems.Add((ForwardDistance(snail.X, snail.Y), () => DrawSnail(graphics, snail)));
            }
        }
        foreach (var arrow in _arrows)
        {
            if (IsVisible(arrow.X, arrow.Y, 8, arrow.Z + 60))
            {
                renderItems.Add((ForwardDistance(arrow.X, arrow.Y), () => DrawArrow(graphics, arrow)));
            }
        }
        renderItems.Add((0, () => DrawPlayer(graphics)));

        foreach (var item in renderItems.OrderByDescending(item => item.Forward))
        {
            item.Draw();
        }
    }

    private void DrawBlock(Graphics graphics, Block block)
    {
        var color = BlockColors[block.ColorIndex % BlockColors.Length];
        var ground = Project(block.X, block.Y);
        var scale = PerspectiveScale(block.X, block.Y);
        using (var shadow = new SolidBrush(Color.FromArgb(38, 91, 77, 61)))
        {
            var shadowWidth = (block.Width + block.Height) * 0.35f * scale;
            var shadowHeight = (block.Width + block.Height) * 0.18f * scale;
            graphics.FillEllipse(shadow, ground.X - shadowWidth / 2 + 5, ground.Y - shadowHeight / 2 + 7,
                shadowWidth, shadowHeight);
        }

        if (block.Movable && MathF.Abs(block.VelocityX) + MathF.Abs(block.VelocityY) > 25)
        {
            var trail = Project(block.X - block.VelocityX * 0.12f, block.Y - block.VelocityY * 0.12f);
            using var trailPen = new Pen(Color.FromArgb(80, 146, 132, 108), Math.Max(1, 3 * scale));
            graphics.DrawLine(trailPen, trail, ground);
        }

        if (block.Shape == BlockShape.Arch)
        {
            const float pillarWidth = 36;
            const float pillarDepth = 52;
            const float pillarHeight = 74;
            var offset = block.Width / 2 - pillarWidth / 2;
            DrawPrism(graphics, block.X - offset, block.Y, pillarWidth, pillarDepth, 0, pillarHeight, color);
            DrawPrism(graphics, block.X + offset, block.Y, pillarWidth, pillarDepth, 0, pillarHeight, color);
            DrawPrism(graphics, block.X, block.Y, block.Width, pillarDepth, pillarHeight - 18, 24, color);
            return;
        }

        if (block.Shape == BlockShape.Tower)
        {
            DrawTower(graphics, block, color);
            return;
        }

        for (var level = 0; level < block.Levels; level++)
        {
            var lift = block.Elevation + level * 20f;
            var levelColor = Color.FromArgb(
                Math.Min(255, color.R + level * 4),
                Math.Min(255, color.G + level * 4),
                Math.Min(255, color.B + level * 4));
            if (block.Shape == BlockShape.Cylinder)
            {
                DrawCylinder(graphics, block.X, block.Y, block.Width, block.Height, lift, 18, levelColor);
            }
            else if (block.Shape == BlockShape.Wedge)
            {
                DrawWedge(graphics, block.X, block.Y, block.Width, block.Height, lift, 20, levelColor);
            }
            else
            {
                DrawPrism(graphics, block.X, block.Y, block.Width, block.Height, lift, 20, levelColor);
            }
        }
        }

        private void DrawTower(Graphics graphics, Block tower, Color color)
        {
            for (var level = 0; level < tower.Levels; level++)
            {
                DrawCylinder(graphics, tower.X, tower.Y, tower.Width, tower.Height, level * 20f, 20, color);
            }

            var top = tower.Levels * 20f;
            var deckColor = ControlPaint.Light(color, 0.1f);
            DrawPrism(graphics, tower.X, tower.Y, tower.Width + 22, tower.Height + 22, top, 14, deckColor);
            foreach (var xOffset in new[] { -tower.Width / 2f, tower.Width / 2f })
            {
                foreach (var yOffset in new[] { -tower.Height / 2f, tower.Height / 2f })
            {
                    DrawPrism(graphics, tower.X + xOffset, tower.Y + yOffset, 18, 18, top + 14, 18, deckColor);
            }
        }
            DrawPrism(graphics, tower.X, tower.Y, 30, 18, top + 14, 10, ControlPaint.Dark(color, 0.18f));
        }

        private void DrawArrow(Graphics graphics, Arrow arrow)
        {
            const float previewTime = 0.045f;
            var tail = Project(arrow.X, arrow.Y, arrow.Z);
            var tip = Project(
                arrow.X + arrow.VelocityX * previewTime,
                arrow.Y + arrow.VelocityY * previewTime,
                arrow.Z + arrow.VelocityZ * previewTime);
            var directionX = tip.X - tail.X;
            var directionY = tip.Y - tail.Y;
            var length = MathF.Sqrt(directionX * directionX + directionY * directionY);
            if (length < 0.1f)
            {
                return;
            }

            directionX /= length;
            directionY /= length;
            var scale = Math.Clamp(PerspectiveScale(arrow.X, arrow.Y), 0.65f, 1.8f);
            var headLength = 8 * scale;
            var headWidth = 3.5f * scale;
            var baseX = tip.X - directionX * headLength;
            var baseY = tip.Y - directionY * headLength;
            using var shaft = new Pen(Color.FromArgb(105, 78, 64), 2 * scale);
            using var head = new Pen(Color.FromArgb(86, 91, 94), 2 * scale);
            graphics.DrawLine(shaft, tail, tip);
            graphics.DrawLine(head, tip.X, tip.Y, baseX - directionY * headWidth, baseY + directionX * headWidth);
            graphics.DrawLine(head, tip.X, tip.Y, baseX + directionY * headWidth, baseY - directionX * headWidth);
    }

    private void DrawPrism(Graphics graphics, float x, float y, float width, float depth, float baseZ, float height, Color color)
    {
        var northWest = Project(x - width / 2, y - depth / 2, baseZ + height);
        var northEast = Project(x + width / 2, y - depth / 2, baseZ + height);
        var southEast = Project(x + width / 2, y + depth / 2, baseZ + height);
        var southWest = Project(x - width / 2, y + depth / 2, baseZ + height);
        var northWestBase = Project(x - width / 2, y - depth / 2, baseZ);
        var northEastBase = Project(x + width / 2, y - depth / 2, baseZ);
        var southEastBase = Project(x + width / 2, y + depth / 2, baseZ);
        var southWestBase = Project(x - width / 2, y + depth / 2, baseZ);
        using var topBrush = new SolidBrush(color);
        using var leftBrush = new SolidBrush(ControlPaint.Dark(color, 0.15f));
        using var rightBrush = new SolidBrush(ControlPaint.Dark(color, 0.25f));
        using var outline = new Pen(Color.FromArgb(125, 102, 91, 77), 1.3f);

        if (_facing.Y < 0)
        {
            graphics.FillPolygon(leftBrush, [southWest, southEast, southEastBase, southWestBase]);
        }
        if (_facing.Y > 0)
        {
            graphics.FillPolygon(leftBrush, [northWest, northEast, northEastBase, northWestBase]);
        }
        if (_facing.X > 0)
        {
            graphics.FillPolygon(rightBrush, [northWest, southWest, southWestBase, northWestBase]);
        }
        if (_facing.X < 0)
        {
            graphics.FillPolygon(rightBrush, [northEast, southEast, southEastBase, northEastBase]);
        }
        graphics.FillPolygon(topBrush, [northWest, northEast, southEast, southWest]);
        graphics.DrawPolygon(outline, [northWest, northEast, southEast, southWest]);
        graphics.DrawLine(outline, northWest, northWestBase);
        graphics.DrawLine(outline, northEast, northEastBase);
        graphics.DrawLine(outline, southEast, southEastBase);
        graphics.DrawLine(outline, southWest, southWestBase);
    }

    private void DrawCylinder(Graphics graphics, float x, float y, float width, float depth, float baseZ, float height, Color color)
    {
        const int segments = 16;
        var top = new PointF[segments];
        var bottom = new PointF[segments];
        using var sideBrush = new SolidBrush(ControlPaint.Dark(color, 0.17f));
        using var topBrush = new SolidBrush(color);
        using var outline = new Pen(Color.FromArgb(125, 102, 91, 77), 1.3f);

        for (var index = 0; index < segments; index++)
        {
            var angle = MathF.PI * 2 * index / segments;
            var worldX = x + MathF.Cos(angle) * width / 2;
            var worldY = y + MathF.Sin(angle) * depth / 2;
            top[index] = Project(worldX, worldY, baseZ + height);
            bottom[index] = Project(worldX, worldY, baseZ);
        }

        for (var index = 0; index < segments; index++)
        {
            var next = (index + 1) % segments;
            var middleX = (MathF.Cos(MathF.PI * 2 * (index + 0.5f) / segments) * width / 2);
            var middleY = (MathF.Sin(MathF.PI * 2 * (index + 0.5f) / segments) * depth / 2);
            if (middleX * _facing.X + middleY * _facing.Y < 0)
            {
                graphics.FillPolygon(sideBrush, [bottom[index], bottom[next], top[next], top[index]]);
            }
        }
        graphics.FillPolygon(topBrush, top);
        graphics.DrawPolygon(outline, top);
    }

    private void DrawWedge(Graphics graphics, float x, float y, float width, float depth, float baseZ, float height, Color color)
    {
        var left = Project(x - width / 2, y, baseZ);
        var right = Project(x + width / 2, y, baseZ);
        var back = Project(x, y - depth / 2, baseZ);
        var front = Project(x, y + depth / 2, baseZ);
        var peak = Project(x, y, baseZ + height);
        using var face = new SolidBrush(color);
        using var side = new SolidBrush(ControlPaint.Dark(color, 0.18f));
        using var outline = new Pen(Color.FromArgb(125, 102, 91, 77), 1.3f);
        graphics.FillPolygon(side, [left, front, peak]);
        graphics.FillPolygon(face, [front, right, peak]);
        graphics.FillPolygon(side, [back, left, peak]);
        graphics.DrawPolygon(outline, [back, right, front, left]);
    }

    private void DrawFriend(Graphics graphics, Friend friend)
    {
        var point = Project(friend.X, friend.Y);
        var scale = PerspectiveScale(friend.X, friend.Y);
        var nearby = Distance(_player, new PointF(friend.X, friend.Y)) < 210;
        DrawBlob(graphics, point, friend.Color, 0.8f * scale, friend.Name, friend.Following || nearby);
    }

    private void DrawSnail(Graphics graphics, Snail snail)
    {
        var point = Project(snail.X, snail.Y);
        var scale = Math.Clamp(PerspectiveScale(snail.X, snail.Y), 0.55f, 1.4f);
        var bob = MathF.Sin(_animationTime * 2 + snail.X * 0.01f) * scale;
        using var shadow = new SolidBrush(Color.FromArgb(42, 79, 74, 63));
        using var body = new SolidBrush(Color.FromArgb(154, 190, 133));
        using var shell = new SolidBrush(snail.ShellColor);
        using var shellOutline = new Pen(Color.FromArgb(125, 78, 61, 55), 1.4f * scale);
        using var spiral = new Pen(Color.FromArgb(145, 105, 75, 58), 1.6f * scale);
        using var eye = new SolidBrush(Color.FromArgb(67, 69, 73));

        graphics.FillEllipse(shadow, point.X - 19 * scale, point.Y + 7 * scale, 38 * scale, 9 * scale);
        PointF[] shellPoints =
        [
            new(point.X - 15 * scale, point.Y + 3 * scale + bob),
            new(point.X - 12 * scale, point.Y - 12 * scale + bob),
            new(point.X - 3 * scale, point.Y - 25 * scale + bob),
            new(point.X + 3 * scale, point.Y - 7 * scale + bob),
            new(point.X + 10 * scale, point.Y + 2 * scale + bob)
        ];
        graphics.FillPolygon(shell, shellPoints);
        graphics.DrawPolygon(shellOutline, shellPoints);
        graphics.DrawArc(spiral, point.X - 11 * scale, point.Y - 14 * scale + bob,
            12 * scale, 13 * scale, 15, 290);

        graphics.FillEllipse(body, point.X - 3 * scale, point.Y - 5 * scale + bob, 20 * scale, 12 * scale);
        using var stalk = new Pen(Color.FromArgb(119, 150, 104), 1.5f * scale);
        graphics.DrawLine(stalk, point.X + 11 * scale, point.Y - 2 * scale + bob,
            point.X + 13 * scale, point.Y - 13 * scale + bob);
        graphics.DrawLine(stalk, point.X + 16 * scale, point.Y - 2 * scale + bob,
            point.X + 19 * scale, point.Y - 11 * scale + bob);
        graphics.FillEllipse(eye, point.X + 11 * scale, point.Y - 15 * scale + bob, 4 * scale, 4 * scale);
        graphics.FillEllipse(eye, point.X + 17 * scale, point.Y - 13 * scale + bob, 4 * scale, 4 * scale);
    }

    private void DrawPlayer(Graphics graphics)
    {
        var point = Project(_player.X, _player.Y);
        var bob = MathF.Sin(_animationTime * 5) * 2;
        var color = _hitFlash > 0 ? Color.FromArgb(239, 177, 166) : Color.FromArgb(126, 201, 188);
        DrawBlob(graphics, new PointF(point.X, point.Y + bob), color, 1.1f, "", false, true);
    }

    private void DrawBlob(Graphics graphics, PointF point, Color color, float scale, string name, bool showName, bool player = false)
    {
        var bob = MathF.Sin(_animationTime * 4 + point.X * 0.01f) * 2;
        using var shadow = new SolidBrush(Color.FromArgb(48, 79, 74, 63));
        graphics.FillEllipse(shadow, point.X - 20 * scale, point.Y + 15 * scale, 40 * scale, 11 * scale);

        using var liquid = new SolidBrush(color);
        using var highlight = new SolidBrush(ControlPaint.Light(color, 0.45f));
        graphics.FillEllipse(liquid, point.X - 18 * scale, point.Y - 17 * scale + bob, 36 * scale, 37 * scale);
        graphics.FillEllipse(liquid, point.X - 25 * scale, point.Y - 4 * scale + bob, 18 * scale, 19 * scale);
        graphics.FillEllipse(liquid, point.X + 8 * scale, point.Y - 11 * scale + bob, 18 * scale, 20 * scale);
        graphics.FillEllipse(highlight, point.X - 10 * scale, point.Y - 12 * scale + bob, 10 * scale, 7 * scale);

        if (player)
        {
            using var backMark = new SolidBrush(Color.FromArgb(190, 202, 231));
            graphics.FillEllipse(backMark, point.X - 3 * scale, point.Y - 13 * scale + bob, 6 * scale, 5 * scale);
        }
        else
        {
            using var eye = new SolidBrush(Color.FromArgb(67, 69, 73));
            graphics.FillEllipse(eye, point.X - 6 * scale, point.Y - 2 * scale + bob, 3.5f * scale, 4.5f * scale);
            graphics.FillEllipse(eye, point.X + 3 * scale, point.Y - 2 * scale + bob, 3.5f * scale, 4.5f * scale);
        }

        if (name.Length > 0 && showName)
        {
            var textSize = TextRenderer.MeasureText(name, Font);
            var label = new Rectangle((int)(point.X - textSize.Width / 2f), (int)(point.Y - 37 * scale), textSize.Width + 10, textSize.Height);
            using var labelBrush = new SolidBrush(Color.FromArgb(220, 255, 253, 247));
            graphics.FillRoundedRectangle(labelBrush, label, 6);
            TextRenderer.DrawText(graphics, name, Font, label, Color.FromArgb(84, 83, 75),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    private void DrawHud(Graphics graphics)
    {
        DrawPanel(graphics, new Rectangle(18, 18, 320, 112));
        TextRenderer.DrawText(graphics, "LITTLE BLOCKS, BIG FEELINGS", HudTitleFont,
            new Point(32, 29), Color.FromArgb(72, 79, 73));
        TextRenderer.DrawText(graphics, "W/S walk   A/D turn   E talk", Font, new Point(32, 59), Color.FromArgb(91, 96, 87));
        TextRenderer.DrawText(graphics, "Explore houses, castles and towers.", Font, new Point(32, 83), Color.FromArgb(91, 96, 87));
        var healthColor = _hitPoints <= StartingHitPoints / 5
            ? Color.FromArgb(178, 82, 75)
            : Color.FromArgb(91, 96, 87);
        TextRenderer.DrawText(graphics, $"Hit points  {_hitPoints:N0} / {StartingHitPoints:N0}", Font,
            new Point(32, 106), healthColor);

        var companions = _friends.Count(friend => friend.Following);
        DrawPanel(graphics, new Rectangle(ClientSize.Width - 192, 18, 174, 54));
        TextRenderer.DrawText(graphics, $"Little friends  {companions}", Font,
            new Rectangle(ClientSize.Width - 181, 31, 155, 28), Color.FromArgb(91, 96, 87),
            TextFormatFlags.VerticalCenter);

        var nearest = _friends.Where(friend => !friend.Following)
            .OrderBy(friend => Distance(_player, new PointF(friend.X, friend.Y)))
            .FirstOrDefault();
        if (nearest is not null && Distance(_player, new PointF(nearest.X, nearest.Y)) < 95)
        {
            DrawPanel(graphics, new Rectangle(ClientSize.Width / 2 - 150, ClientSize.Height - 68, 300, 42));
            TextRenderer.DrawText(graphics, $"E  talk to {nearest.Name}", Font,
                new Rectangle(ClientSize.Width / 2 - 140, ClientSize.Height - 64, 280, 34),
                Color.FromArgb(91, 96, 87), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        if (_messageTime > 0)
        {
            var box = new Rectangle(18, ClientSize.Height - 76, ClientSize.Width - 36, 54);
            DrawPanel(graphics, box);
            TextRenderer.DrawText(graphics, _message, Font, new Rectangle(box.X + 16, box.Y + 7, box.Width - 32, box.Height - 14),
                Color.FromArgb(82, 84, 76), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    private static void DrawPanel(Graphics graphics, Rectangle rect)
    {
        using var brush = new SolidBrush(Color.FromArgb(232, 255, 253, 247));
        graphics.FillRoundedRectangle(brush, rect, 12);
    }

    private PointF Project(float x, float y, float z = 0)
    {
        var point = ToCameraSpace(x, y);
        return ProjectCameraSpace(point.Lateral, point.Forward, z);
    }

    private (float Lateral, float Forward) ToCameraSpace(float x, float y)
    {
        var relativeX = x - _player.X;
        var relativeY = y - _player.Y;
        var rightX = -_facing.Y;
        var rightY = _facing.X;
        return (relativeX * rightX + relativeY * rightY,
            relativeX * _facing.X + relativeY * _facing.Y);
    }

    private PointF ProjectCameraSpace(float lateral, float forward, float z = 0)
    {
        var depth = Math.Max(NearPlane, CameraDistance + forward);
        var centerX = ClientSize.Width / 2f;
        var horizonY = ClientSize.Height * 0.25f;
        return new PointF(
            centerX + FocalLength * lateral / depth,
            horizonY + FocalLength * (CameraHeight + LookAhead - z) / depth);
    }

    private float ForwardDistance(float x, float y) => ToCameraSpace(x, y).Forward;

    private float CameraDepth(float x, float y) => CameraDistance + ForwardDistance(x, y);

    private bool IsVisible(float x, float y, float worldRadius, float height)
    {
        var camera = ToCameraSpace(x, y);
        var depth = CameraDistance + camera.Forward;
        if (depth <= NearPlane)
        {
            return false;
        }

        const float margin = 96;
        var screenX = ClientSize.Width / 2f + FocalLength * camera.Lateral / depth;
        var horizontalRadius = FocalLength * worldRadius / depth;
        var horizonY = ClientSize.Height * 0.25f;
        var groundY = horizonY + FocalLength * (CameraHeight + LookAhead) / depth;
        var topY = horizonY + FocalLength * (CameraHeight + LookAhead - height) / depth;
        return screenX + horizontalRadius >= -margin &&
            screenX - horizontalRadius <= ClientSize.Width + margin &&
            Math.Max(groundY, topY) >= -margin &&
            Math.Min(groundY, topY) <= ClientSize.Height + margin;
    }

    private float PerspectiveScale(float x, float y) =>
        CameraDistance / Math.Max(NearPlane, CameraDepth(x, y));

    private static float Distance(PointF first, PointF second)
    {
        var dx = first.X - second.X;
        var dy = first.Y - second.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private sealed class Block(
        float x,
        float y,
        float width,
        float height,
        BlockShape shape,
        int levels,
        int colorIndex,
        bool movable,
        int chunkX,
        int chunkY,
        float elevation)
    {
        public float X = x;
        public float Y = y;
        public float Width { get; } = width;
        public float Height { get; } = height;
        public BlockShape Shape { get; } = shape;
        public int Levels { get; } = levels;
        public int ColorIndex { get; } = colorIndex;
        public bool Movable { get; } = movable;
        public int ChunkX = chunkX;
        public int ChunkY = chunkY;
        public float Elevation { get; set; } = elevation;
        public float VelocityX;
        public float VelocityY;
        public float VelocityElevation;
        public float ShotTimer;
        public RectangleF Bounds => BoundsAt(new PointF(X, Y));
        public RectangleF BoundsAt(PointF position) =>
            new(position.X - Width / 2, position.Y - Height / 2, Width, Height);
    }

    private sealed class Arrow(
        float x,
        float y,
        float z,
        float velocityX,
        float velocityY,
        float velocityZ,
        BodyHandle bodyHandle)
    {
        public float X = x;
        public float Y = y;
        public float Z = z;
        public float VelocityX = velocityX;
        public float VelocityY = velocityY;
        public float VelocityZ = velocityZ;
        public BodyHandle BodyHandle { get; } = bodyHandle;
        public float Age;
    }

    private sealed class Friend(string name, string attitude, PointF position, Color color)
    {
        public string Name { get; } = name;
        public string Attitude { get; } = attitude;
        public float X = position.X;
        public float Y = position.Y;
        public Color Color { get; } = color;
        public bool Following;
    }

    private sealed class Snail
    {
        private readonly Random _random;
        private readonly float _minX;
        private readonly float _minY;
        private readonly float _maxX;
        private readonly float _maxY;

        public Snail(int regionX, int regionY, float minX, float minY, float maxX, float maxY, Color shellColor, int seed)
        {
            RegionX = regionX;
            RegionY = regionY;
            _minX = minX;
            _minY = minY;
            _maxX = maxX;
            _maxY = maxY;
            ShellColor = shellColor;
            _random = new Random(seed ^ 0x13579BDF);
            X = minX + (float)_random.NextDouble() * (maxX - minX);
            Y = minY + (float)_random.NextDouble() * (maxY - minY);
            ChooseTarget();
        }

        public int RegionX { get; }
        public int RegionY { get; }
        public float X;
        public float Y;
        public float TargetX { get; private set; }
        public float TargetY { get; private set; }
        public Color ShellColor { get; }

        public void ChooseTarget()
        {
            TargetX = _minX + (float)_random.NextDouble() * (_maxX - _minX);
            TargetY = _minY + (float)_random.NextDouble() * (_maxY - _minY);
        }
    }

    private enum BlockShape
    {
        Cube,
        Beam,
        Cylinder,
        Wedge,
        Arch,
        Tower
    }
}

internal static class GraphicsExtensions
{
    public static void FillRoundedRectangle(this Graphics graphics, Brush brush, Rectangle bounds, int radius)
    {
        using var path = new System.Drawing.Drawing2D.GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        graphics.FillPath(brush, path);
    }
}
