using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuUtilities;
using BepuUtilities.Memory;

namespace LittleBlocks.Android;

internal sealed class GamePhysics : IDisposable
{
    private const float PhysicsStep = 1f / 60f;

    private readonly BufferPool _bufferPool = new();
    private readonly Simulation _simulation;
    private readonly Dictionary<(float Width, float Height, float Depth), TypedIndex> _boxShapes = [];
    private readonly Dictionary<int, StaticHandle> _staticBodies = [];
    private readonly BodyHandle _playerBody;
    private float _physicsAccumulator;
    private int _nextStaticId;

    public GamePhysics(float playerX, float playerZ)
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
            new Vector3(playerX, 21, playerZ), playerInertia, playerShapeIndex, 0.01f));
    }

    public Vector3 PlayerPosition => _simulation.Bodies[_playerBody].Pose.Position;

    public int AddStaticBox(float x, float z, float width, float depth, float height, float elevation = 0)
    {
        var shape = GetBoxShape(width, height, depth);
        var handle = _simulation.Statics.Add(new StaticDescription(
            new Vector3(x, elevation + height / 2, z), shape));
        var id = ++_nextStaticId;
        _staticBodies.Add(id, handle);
        return id;
    }

    public void RemoveStaticBox(int id)
    {
        if (_staticBodies.Remove(id, out var handle))
        {
            _simulation.Statics.Remove(handle);
        }
    }

    public BodyHandle AddDynamicBox(
        float x,
        float z,
        float width,
        float depth,
        float height,
        float elevation,
        Vector3 velocity)
    {
        var box = new Box(width, height, depth);
        var shape = GetBoxShape(width, height, depth);
        var body = _simulation.Bodies.Add(BodyDescription.CreateDynamic(
            new Vector3(x, elevation + height / 2, z),
            box.ComputeInertia(1.2f),
            shape,
            0.01f));
        _simulation.Bodies[body].Velocity.Linear = velocity;
        return body;
    }

    public Vector3 GetBodyPosition(BodyHandle handle) => _simulation.Bodies[handle].Pose.Position;

    public void SetPlayerVelocity(float velocityX, float velocityZ)
    {
        var player = _simulation.Bodies[_playerBody];
        if (MathF.Abs(velocityX) + MathF.Abs(velocityZ) > 0.01f)
        {
            player.Awake = true;
        }

        var verticalVelocity = player.Velocity.Linear.Y;
        player.Velocity.Linear = new Vector3(velocityX, verticalVelocity, velocityZ);
    }

    public void Step(float elapsed)
    {
        _physicsAccumulator += elapsed;
        while (_physicsAccumulator >= PhysicsStep)
        {
            _simulation.Timestep(PhysicsStep);
            _physicsAccumulator -= PhysicsStep;
        }
    }

    public void RemoveBody(BodyHandle handle) => _simulation.Bodies.Remove(handle);

    public void Dispose()
    {
        _simulation.Dispose();
        _bufferPool.Clear();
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
}
