using System.Numerics;
using BepuPhysics;
using Microsoft.Maui.Graphics;

namespace LittleBlocks.Android;

internal sealed class GameWorld : IDrawable
{
    private const int ChunkSize = 840;
    private const int ChunkRadius = 2;
    private const int GridSize = 80;
    private const int SnailRegionSize = GridSize * 8;
    private const float TowerRange = GridSize * 10;
    private const float SnailSpeed = 12;
    private const float WalkSpeed = 190;
    private const float CameraAxis = 0.70710678f;
    private const float CameraPitchCos = 0.76604444f;
    private const float CameraPitchSin = 0.64278761f;
    private const float CameraDistance = 2400;
    private const float CameraFocalLength = 1800;
    private const float CameraHeight = CameraDistance * CameraPitchSin / CameraPitchCos;
    private const float CameraNearPlane = 120;
    private const int StartingHitPoints = 1000;

    private static readonly Color[] BlockColors =
    [
        Color.FromArgb("#EFB1A6"),
        Color.FromArgb("#F4D390"),
        Color.FromArgb("#B0CFB7"),
        Color.FromArgb("#A8C7DE"),
        Color.FromArgb("#CCB8DA"),
        Color.FromArgb("#F0DAB9")
    ];

    private readonly Dictionary<(int X, int Y), WorldChunk> _chunks = [];
    private readonly Dictionary<(int X, int Y), Snail> _snails = [];
    private readonly HashSet<(int X, int Y)> _killedSnailRegions = [];
    private readonly List<Arrow> _arrows = [];
    private readonly List<Friend> _friends = [];
    private readonly List<Puddle> _puddles = [];
    private readonly List<RenderItem> _renderItems = [];
    private float _playerX = ChunkSize / 2f;
    private float _playerY = ChunkSize / 2f + 280;
    private readonly GamePhysics _physics;
    private readonly Dictionary<(int X, int Y), List<int>> _chunkPhysics = [];
    private readonly Dictionary<Tower, int> _towerPhysics = [];
    private readonly List<FallenBlock> _fallenBlocks = [];
    private float _facingX;
    private float _facingY = -1;
    private float _moveHorizontal;
    private float _moveVertical;
    private float _animationTime;
    private int _currentChunkX = int.MinValue;
    private int _currentChunkY = int.MinValue;
    private int _hitPoints = StartingHitPoints;
    private int _snailsKilled;
    private string _message = "A quiet little world, waiting to be rearranged.";
    private float _messageTime = 5;

    public int HitPoints => _hitPoints;
    public event Action<GameSoundEffect>? SoundEffectRequested;

    public GameWorld()
    {
        _physics = new GamePhysics(_playerX, _playerY);
        EnsureNearbyWorld();
        _friends.Add(new Friend("Mallow", "helper", _playerX + 55, _playerY + 35, Color.FromArgb("#F5B8AB")));
        _friends.Add(new Friend("Moss", "helper", _playerX - 95, _playerY + 80, Color.FromArgb("#B4CFAE")));
        _friends.Add(new Friend("Pip", "shy", _playerX + 160, _playerY + 115, Color.FromArgb("#AFCBE2")));
        _friends.Add(new Friend("Bramble", "grumpy", _playerX - 190, _playerY - 65, Color.FromArgb("#BFCFA4")));
        _friends.Add(new Friend("Dewdrop", "curious", _playerX + 120, _playerY - 170, Color.FromArgb("#D4B8DB")));
    }

    public void SetInput(float horizontal, float vertical)
    {
        _moveHorizontal = Math.Clamp(horizontal, -1, 1);
        _moveVertical = Math.Clamp(vertical, -1, 1);
    }

    public void Update(float elapsed)
    {
        elapsed = Math.Clamp(elapsed, 0, 0.05f);
        _animationTime += elapsed;

        var inputLength = MathF.Sqrt(_moveHorizontal * _moveHorizontal + _moveVertical * _moveVertical);
        var moveX = (_moveHorizontal + _moveVertical) * CameraAxis;
        var moveY = (_moveVertical - _moveHorizontal) * CameraAxis;
        if (inputLength > 1)
        {
            moveX /= inputLength;
            moveY /= inputLength;
        }

        if (inputLength > 0.04f)
        {
            _facingX = moveX / Math.Min(inputLength, 1);
            _facingY = moveY / Math.Min(inputLength, 1);
        }
        else
        {
            moveX = 0;
            moveY = 0;
        }

        _physics.SetPlayerVelocity(moveX * WalkSpeed, moveY * WalkSpeed);
        _physics.Step(elapsed);
        var playerPosition = _physics.PlayerPosition;
        _playerX = playerPosition.X;
        _playerY = playerPosition.Z;

        foreach (var block in _fallenBlocks)
        {
            var position = _physics.GetBodyPosition(block.Body);
            block.X = position.X;
            block.Y = position.Z;
            block.Elevation = Math.Max(0, position.Y - block.Height / 2);
        }

        EnsureNearbyWorld();
        TryToppleTower();
        UpdateTowers(elapsed);
        UpdateArrows(elapsed);
        UpdatePuddles(elapsed);
        UpdateSnails(elapsed);
        UpdateFollowers(elapsed);
        _messageTime = Math.Max(0, _messageTime - elapsed);
    }

    public void Interact()
    {
        var nearest = _friends
            .Where(friend => !friend.Following)
            .OrderBy(friend => Distance(_playerX, _playerY, friend.X, friend.Y))
            .FirstOrDefault();

        if (nearest is null || Distance(_playerX, _playerY, nearest.X, nearest.Y) > 120)
        {
            Say("No one nearby. Try exploring around the block stacks!");
            return;
        }

        if (nearest.Attitude == "helper")
        {
            nearest.Following = true;
            Say($"{nearest.Name}: \"I'd love to come along!\"");
        }
        else if (nearest.Attitude == "shy")
        {
            Say($"{nearest.Name}: \"Oh! You seem kind.\"");
        }
        else if (nearest.Attitude == "grumpy")
        {
            Say($"{nearest.Name}: \"These blocks were tidier before you arrived.\"");
        }
        else
        {
            Say($"{nearest.Name}: \"What happens if we stack the round ones?\"");
        }
    }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        canvas.FillColor = Color.FromArgb("#B7C7BE");
        canvas.FillRectangle(dirtyRect);

        var scale = Math.Clamp(Math.Min(dirtyRect.Width / 620f, dirtyRect.Height / 1000f), 0.42f, 0.82f);
        DrawFloor(canvas, dirtyRect);
        DrawGrid(canvas, dirtyRect, scale);

        _renderItems.Clear();
        foreach (var chunk in _chunks.Values)
        {
            AddChunkRenderItems(chunk);
        }

        foreach (var block in _fallenBlocks)
        {
            _renderItems.Add(new RenderItem(ForwardDistance(block.X, block.Y), RenderItemKind.FallenBlock,
                block.X, block.Y, FallenBlock: block));
        }

        foreach (var friend in _friends)
        {
            _renderItems.Add(new RenderItem(ForwardDistance(friend.X, friend.Y), RenderItemKind.Friend,
                friend.X, friend.Y, Friend: friend));
        }

        foreach (var puddle in _puddles)
        {
            _renderItems.Add(new RenderItem(ForwardDistance(puddle.X, puddle.Y), RenderItemKind.Puddle,
                puddle.X, puddle.Y, Puddle: puddle));
        }

        foreach (var snail in _snails.Values)
        {
            _renderItems.Add(new RenderItem(ForwardDistance(snail.X, snail.Y), RenderItemKind.Snail,
                snail.X, snail.Y, Snail: snail));
        }

        foreach (var arrow in _arrows)
        {
            _renderItems.Add(new RenderItem(ForwardDistance(arrow.X, arrow.Y), RenderItemKind.Arrow,
                arrow.X, arrow.Y, Arrow: arrow));
        }

        _renderItems.Add(new RenderItem(ForwardDistance(_playerX, _playerY), RenderItemKind.Player,
            _playerX, _playerY));
        _renderItems.Sort(static (left, right) =>
        {
            var depthOrder = right.Forward.CompareTo(left.Forward);
            return depthOrder != 0 ? depthOrder : left.Kind.CompareTo(right.Kind);
        });

        foreach (var item in _renderItems)
        {
            switch (item.Kind)
            {
                case RenderItemKind.Block:
                    DrawBlock(canvas, dirtyRect, scale, item.X, item.Y, item.Width, item.Depth,
                        item.Height, item.Elevation, BlockColors[item.ColorIndex]);
                    break;
                case RenderItemKind.Tower:
                    DrawTowerShape(canvas, dirtyRect, scale, item.X, item.Y,
                        item.Levels, BlockColors[item.ColorIndex]);
                    break;
                case RenderItemKind.FallenBlock:
                    var block = item.FallenBlock!;
                    DrawBlock(canvas, dirtyRect, scale, block.X, block.Y, block.Width, block.Depth,
                        block.Height, block.Elevation, BlockColors[block.ColorIndex]);
                    break;
                case RenderItemKind.Friend:
                    DrawFriend(canvas, dirtyRect, scale, item.Friend!);
                    break;
                case RenderItemKind.Puddle:
                    DrawPuddle(canvas, dirtyRect, scale, item.Puddle!);
                    break;
                case RenderItemKind.Snail:
                    DrawSnail(canvas, dirtyRect, scale, item.Snail!);
                    break;
                case RenderItemKind.Arrow:
                    DrawArrow(canvas, dirtyRect, scale, item.Arrow!);
                    break;
                case RenderItemKind.Player:
                    DrawPlayer(canvas, dirtyRect, scale);
                    break;
            }
        }

        DrawHud(canvas, dirtyRect);
    }

    private void EnsureNearbyWorld()
    {
        var chunkX = (int)MathF.Floor(_playerX / ChunkSize);
        var chunkY = (int)MathF.Floor(_playerY / ChunkSize);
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
                if (!_chunks.ContainsKey(key))
                {
                    var chunk = GenerateChunk(x, y);
                    _chunks.Add(key, chunk);
                    AddChunkPhysics(key, chunk);
                }
            }
        }

        foreach (var key in _chunks.Keys.Where(key => !desired.Contains(key)).ToArray())
        {
            RemoveChunkPhysics(key);
            _chunks.Remove(key);
        }

        EnsureSnails(chunkX, chunkY);
        _currentChunkX = chunkX;
        _currentChunkY = chunkY;
    }

    private void EnsureSnails(int chunkX, int chunkY)
    {
        var minX = (chunkX - ChunkRadius) * ChunkSize;
        var minY = (chunkY - ChunkRadius) * ChunkSize;
        var maxX = (chunkX + ChunkRadius + 1) * ChunkSize;
        var maxY = (chunkY + ChunkRadius + 1) * ChunkSize;
        var minCellX = (int)MathF.Floor(minX / (float)SnailRegionSize);
        var minCellY = (int)MathF.Floor(minY / (float)SnailRegionSize);
        var maxCellX = (int)MathF.Ceiling(maxX / (float)SnailRegionSize) - 1;
        var maxCellY = (int)MathF.Ceiling(maxY / (float)SnailRegionSize) - 1;
        var desired = new HashSet<(int X, int Y)>();

        for (var x = minCellX; x <= maxCellX; x++)
        {
            for (var y = minCellY; y <= maxCellY; y++)
            {
                var key = (x, y);
                desired.Add(key);
                if (!_snails.ContainsKey(key) && !_killedSnailRegions.Contains(key))
                {
                    _snails.Add(key, CreateSnail(x, y));
                }
            }
        }

        foreach (var key in _snails.Keys.Where(key => !desired.Contains(key)).ToArray())
        {
            _snails.Remove(key);
        }
    }

    private static Snail CreateSnail(int regionX, int regionY)
    {
        var seed = unchecked(regionX * 73856093 ^ regionY * 19349663 ^ 0x2F6E2B1);
        var random = new Random(seed);
        var minX = regionX * SnailRegionSize + 28;
        var minY = regionY * SnailRegionSize + 28;
        var maxX = (regionX + 1) * SnailRegionSize - 28;
        var maxY = (regionY + 1) * SnailRegionSize - 28;
        var shellColor = BlockColors[random.Next(BlockColors.Length)];
        return new Snail(minX, minY, maxX, maxY, shellColor, seed);
    }

    private static WorldChunk GenerateChunk(int chunkX, int chunkY)
    {
        var seed = unchecked(chunkX * 73856093 ^ chunkY * 19349663 ^ 0x51ED270B);
        var random = new Random(seed);
        var centerX = (chunkX + 0.5f) * ChunkSize + random.Next(-55, 56);
        var centerY = (chunkY + 0.5f) * ChunkSize + random.Next(-55, 56);
        var color = random.Next(BlockColors.Length);
        var towers = new List<Tower>();
        var towerCount = random.Next(100) < 18 ? 2 : 1;

        for (var index = 0; index < towerCount; index++)
        {
            var angle = random.NextDouble() * Math.PI * 2;
            var distance = random.Next(335, 396);
            towers.Add(new Tower(
                centerX + (float)Math.Cos(angle) * distance,
                centerY + (float)Math.Sin(angle) * distance,
                random.Next(15, 25),
                random.Next(BlockColors.Length),
                (float)random.NextDouble() * 3.5f));
        }

        var decorations = new List<Decoration>();
        for (var index = 0; index < 7; index++)
        {
            var angle = random.NextDouble() * Math.PI * 2;
            var distance = random.Next(245, 360);
            decorations.Add(new Decoration(
                centerX + (float)Math.Cos(angle) * distance,
                centerY + (float)Math.Sin(angle) * distance,
                random.Next(34, 66),
                random.Next(34, 66),
                random.Next(2) == 0 ? 1 : 2,
                random.Next(BlockColors.Length)));
        }

        return new WorldChunk(
            centerX,
            centerY,
            color,
            random.Next(100) < 38,
            towers,
            decorations);
    }

    private void AddChunkPhysics((int X, int Y) key, WorldChunk chunk)
    {
        _chunkPhysics.Add(key, []);
        var x = chunk.CenterX;
        var y = chunk.CenterY;

        if (chunk.IsCastle)
        {
            AddCollider(key, x, y - 150, 260, 42, 60);
            AddCollider(key, x, y + 150, 260, 42, 60);
            AddCollider(key, x - 110, y, 42, 260, 60);
            AddCollider(key, x + 110, y, 42, 260, 60);
            foreach (var xOffset in new[] { -110f, 110f })
            {
                foreach (var yOffset in new[] { -150f, 150f })
                {
                    AddCollider(key, x + xOffset, y + yOffset, 82, 82, 18 * 20 + 14);
                }
            }
        }
        else
        {
            AddCollider(key, x, y - 112, 250, 42, 60);
            AddCollider(key, x - 104, y, 42, 180, 60);
            AddCollider(key, x + 104, y, 42, 180, 60);
            AddCollider(key, x - 79, y + 112, 92, 42, 60);
            AddCollider(key, x + 79, y + 112, 92, 42, 60);
            AddCollider(key, x, y + 112, 66, 42, 40, 60);
            AddCollider(key, x, y - 45, 205, 56, 20, 60);
            AddCollider(key, x, y + 26, 205, 56, 20, 60);
        }

        foreach (var decoration in chunk.Decorations)
        {
            AddCollider(key, decoration.X, decoration.Y, decoration.Width, decoration.Depth,
                decoration.Levels * 20);
        }

        foreach (var tower in chunk.Towers)
        {
            _towerPhysics.Add(tower,
                AddCollider(key, tower.X, tower.Y, 82, 82, tower.Levels * 20 + 14));
        }
    }

    private int AddCollider(
        (int X, int Y) key,
        float x,
        float y,
        float width,
        float depth,
        float height,
        float elevation = 0)
    {
        var handle = _physics.AddStaticBox(x, y, width, depth, height, elevation);
        _chunkPhysics[key].Add(handle);
        return handle;
    }

    private void RemoveChunkPhysics((int X, int Y) key)
    {
        foreach (var handle in _chunkPhysics[key])
        {
            _physics.RemoveStaticBox(handle);
        }

        _chunkPhysics.Remove(key);
        foreach (var tower in _chunks[key].Towers)
        {
            _towerPhysics.Remove(tower);
        }

        foreach (var block in _fallenBlocks.Where(block => block.Chunk == key).ToArray())
        {
            _physics.RemoveBody(block.Body);
            _fallenBlocks.Remove(block);
        }
    }

    private void DrawGrid(ICanvas canvas, RectF bounds, float scale)
    {
        canvas.StrokeColor = Color.FromArgb("#C5BFAF");
        canvas.StrokeSize = 1;
        var minX = MathF.Floor((_playerX - 2600) / GridSize) * GridSize;
        var maxX = _playerX + 2600;
        var minY = MathF.Floor((_playerY - 2600) / GridSize) * GridSize;
        var maxY = _playerY + 2600;

        for (var x = minX; x <= maxX; x += GridSize)
        {
            var start = ToScreen(x, minY, 0, bounds, scale);
            var end = ToScreen(x, maxY, 0, bounds, scale);
            canvas.DrawLine(start, end);
        }

        for (var y = minY; y <= maxY; y += GridSize)
        {
            var start = ToScreen(minX, y, 0, bounds, scale);
            var end = ToScreen(maxX, y, 0, bounds, scale);
            canvas.DrawLine(start, end);
        }
    }

    private void DrawFloor(ICanvas canvas, RectF bounds)
    {
        const float halfWidth = 6000;
        const float near = -1800;
        const float far = 6500;
        var corners = new[]
        {
            ToScreenFromCameraSpace(-halfWidth, near, 0, bounds),
            ToScreenFromCameraSpace(halfWidth, near, 0, bounds),
            ToScreenFromCameraSpace(halfWidth, far, 0, bounds),
            ToScreenFromCameraSpace(-halfWidth, far, 0, bounds)
        };
        var floor = CreateQuad(corners[0], corners[1], corners[2], corners[3]);
        canvas.FillColor = Color.FromArgb("#EFEADD");
        canvas.FillPath(floor);
    }

    private void AddChunkRenderItems(WorldChunk chunk)
    {
        var x = chunk.CenterX;
        var y = chunk.CenterY;

        if (chunk.IsCastle)
        {
            AddBlockRenderItem(x, y - 150, 260, 42, 60, 0, chunk.ColorIndex);
            AddBlockRenderItem(x, y + 150, 260, 42, 60, 0, chunk.ColorIndex);
            AddBlockRenderItem(x - 110, y, 42, 260, 60, 0, chunk.ColorIndex);
            AddBlockRenderItem(x + 110, y, 42, 260, 60, 0, chunk.ColorIndex);
            foreach (var xOffset in new[] { -110f, 110f })
            {
                foreach (var yOffset in new[] { -150f, 150f })
                {
                    AddTowerRenderItem(x + xOffset, y + yOffset, 18, chunk.ColorIndex);
                }
            }
        }
        else
        {
            AddBlockRenderItem(x, y - 112, 250, 42, 60, 0, chunk.ColorIndex);
            AddBlockRenderItem(x - 104, y, 42, 180, 60, 0, chunk.ColorIndex);
            AddBlockRenderItem(x + 104, y, 42, 180, 60, 0, chunk.ColorIndex);
            AddBlockRenderItem(x - 79, y + 112, 92, 42, 60, 0, chunk.ColorIndex);
            AddBlockRenderItem(x + 79, y + 112, 92, 42, 60, 0, chunk.ColorIndex);
            AddBlockRenderItem(x, y + 112, 66, 42, 40, 60, (chunk.ColorIndex + 2) % BlockColors.Length);
            AddBlockRenderItem(x, y - 45, 205, 56, 20, 60, (chunk.ColorIndex + 3) % BlockColors.Length);
            AddBlockRenderItem(x, y + 26, 205, 56, 20, 60, (chunk.ColorIndex + 3) % BlockColors.Length);
        }

        foreach (var decoration in chunk.Decorations)
        {
            AddBlockRenderItem(decoration.X, decoration.Y, decoration.Width, decoration.Depth,
                decoration.Levels * 20, 0, decoration.ColorIndex);
        }

        foreach (var tower in chunk.Towers)
        {
            if (!tower.Collapsed)
            {
                AddTowerRenderItem(tower.X, tower.Y, tower.Levels, tower.ColorIndex);
            }
        }
    }

    private void AddBlockRenderItem(
        float x,
        float y,
        float width,
        float depth,
        float height,
        float elevation,
        int colorIndex)
    {
        _renderItems.Add(new RenderItem(ForwardDistance(x, y), RenderItemKind.Block,
            x, y, width, depth, height, elevation, colorIndex));
    }

    private void AddTowerRenderItem(float x, float y, int levels, int colorIndex)
    {
        _renderItems.Add(new RenderItem(ForwardDistance(x, y), RenderItemKind.Tower,
            x, y, ColorIndex: colorIndex, Levels: levels));
    }

    private void DrawBlock(
        ICanvas canvas,
        RectF bounds,
        float scale,
        float x,
        float y,
        float width,
        float depth,
        float height,
        float elevation,
        Color color)
    {
        var halfWidth = width / 2;
        var halfDepth = depth / 2;
        var topA = ToScreen(x - halfWidth, y - halfDepth, elevation + height, bounds, scale);
        var topB = ToScreen(x + halfWidth, y - halfDepth, elevation + height, bounds, scale);
        var topC = ToScreen(x + halfWidth, y + halfDepth, elevation + height, bounds, scale);
        var topD = ToScreen(x - halfWidth, y + halfDepth, elevation + height, bounds, scale);
        var bottomA = ToScreen(x - halfWidth, y - halfDepth, elevation, bounds, scale);
        var bottomB = ToScreen(x + halfWidth, y - halfDepth, elevation, bounds, scale);
        var bottomC = ToScreen(x + halfWidth, y + halfDepth, elevation, bounds, scale);
        var bottomD = ToScreen(x - halfWidth, y + halfDepth, elevation, bounds, scale);

        var shadowLeft = Math.Min(Math.Min(bottomA.X, bottomB.X), Math.Min(bottomC.X, bottomD.X));
        var shadowTop = Math.Min(Math.Min(bottomA.Y, bottomB.Y), Math.Min(bottomC.Y, bottomD.Y));
        var shadowRight = Math.Max(Math.Max(bottomA.X, bottomB.X), Math.Max(bottomC.X, bottomD.X));
        var shadowBottom = Math.Max(Math.Max(bottomA.Y, bottomB.Y), Math.Max(bottomC.Y, bottomD.Y));
        var shadowWidth = Math.Max(2, (shadowRight - shadowLeft) * 1.12f);
        var shadowHeight = Math.Max(2, (shadowBottom - shadowTop) * 1.18f);
        canvas.FillColor = Color.FromRgba(101, 119, 111, 75);
        canvas.FillEllipse((shadowLeft + shadowRight - shadowWidth) / 2,
            (shadowTop + shadowBottom - shadowHeight) / 2, shadowWidth, shadowHeight);

        var xFace = CreateQuad(topA, topD, bottomD, bottomA);
        var yFace = CreateQuad(topB, topA, bottomA, bottomB);
        var topFace = CreateQuad(topA, topB, topC, topD);
        canvas.FillColor = Color.FromArgb("#8A786D");
        canvas.FillPath(xFace);
        canvas.FillColor = Color.FromArgb("#71645D");
        canvas.FillPath(yFace);
        canvas.FillColor = color;
        canvas.FillPath(topFace);
        canvas.StrokeColor = Color.FromArgb("#806F63");
        canvas.StrokeSize = 1;
        canvas.DrawPath(xFace);
        canvas.DrawPath(yFace);
        canvas.DrawPath(topFace);
    }

    private void DrawTowerShape(ICanvas canvas, RectF bounds, float scale, float x, float y, int levels, Color color)
    {
        DrawBlock(canvas, bounds, scale, x, y, 62, 62, levels * 20, 0, color);
        canvas.StrokeColor = Color.FromArgb("#806F63");
        canvas.StrokeSize = 1;
        for (var level = 1; level < levels; level++)
        {
            var elevation = level * 20;
            canvas.DrawLine(
                ToScreen(x - 31, y - 31, elevation, bounds, scale),
                ToScreen(x - 31, y + 31, elevation, bounds, scale));
            canvas.DrawLine(
                ToScreen(x - 31, y - 31, elevation, bounds, scale),
                ToScreen(x + 31, y - 31, elevation, bounds, scale));
        }

        DrawBlock(canvas, bounds, scale, x, y, 82, 82, 14, levels * 20, color);
        var top = ToScreen(x, y, levels * 20 + 14, bounds, scale);
        canvas.FillColor = Color.FromArgb("#6F655D");
        canvas.FillEllipse(top.X - 5 * scale, top.Y - 17 * scale, 10 * scale, 10 * scale);
    }

    private static PathF CreateQuad(PointF first, PointF second, PointF third, PointF fourth)
    {
        var path = new PathF();
        path.MoveTo(first.X, first.Y);
        path.LineTo(second.X, second.Y);
        path.LineTo(third.X, third.Y);
        path.LineTo(fourth.X, fourth.Y);
        path.Close();
        return path;
    }

    private void DrawFriend(ICanvas canvas, RectF bounds, float scale, Friend friend)
    {
        var point = ToScreen(friend.X, friend.Y, 0, bounds, scale);
        var size = PerspectiveScale(friend.X, friend.Y);
        canvas.FillColor = friend.Color;
        canvas.FillEllipse(point.X - 11 * size, point.Y - 16 * size, 22 * size, 24 * size);
        canvas.FillColor = Color.FromArgb("#4B4B4B");
        canvas.FillEllipse(point.X - 5 * size, point.Y - 7 * size, 3 * size, 3 * size);
        canvas.FillEllipse(point.X + 2 * size, point.Y - 7 * size, 3 * size, 3 * size);

        if (friend.Following || Distance(_playerX, _playerY, friend.X, friend.Y) < 210)
        {
            DrawLabel(canvas, friend.Name, point.X - 38 * size, point.Y - 37 * size,
                76 * size, 18 * size, 10 * size);
        }
    }

    private void DrawSnail(ICanvas canvas, RectF bounds, float scale, Snail snail)
    {
        var point = ToScreen(snail.X, snail.Y, 0, bounds, scale);
        var size = Math.Clamp(scale * PerspectiveScale(snail.X, snail.Y), 0.45f, 1.5f);
        canvas.FillColor = Color.FromArgb("#62726B");
        canvas.FillEllipse(point.X - 15 * size, point.Y + 3 * size, 30 * size, 8 * size);
        canvas.FillColor = Color.FromArgb("#9ABE85");
        canvas.FillEllipse(point.X - 3 * size, point.Y - 7 * size, 20 * size, 13 * size);

        var shell = new PathF();
        shell.MoveTo(point.X - 13 * size, point.Y + 1 * size);
        shell.LineTo(point.X - 8 * size, point.Y - 12 * size);
        shell.LineTo(point.X - 2 * size, point.Y - 27 * size);
        shell.LineTo(point.X + 4 * size, point.Y - 5 * size);
        shell.LineTo(point.X + 9 * size, point.Y + 1 * size);
        shell.Close();
        canvas.FillColor = snail.ShellColor;
        canvas.FillPath(shell);
        canvas.StrokeColor = Color.FromArgb("#735E55");
        canvas.StrokeSize = 1.2f * size;
        canvas.DrawPath(shell);
        canvas.StrokeColor = Color.FromArgb("#735E55");
        canvas.DrawLine(point.X + 12 * size, point.Y - 3 * size, point.X + 14 * size, point.Y - 14 * size);
        canvas.FillColor = Color.FromArgb("#494949");
        canvas.FillEllipse(point.X + 12 * size, point.Y - 16 * size, 4 * size, 4 * size);
    }

    private void DrawPuddle(ICanvas canvas, RectF bounds, float scale, Puddle puddle)
    {
        var point = ToScreen(puddle.X, puddle.Y, 0, bounds, scale);
        var size = Math.Clamp(scale * PerspectiveScale(puddle.X, puddle.Y), 0.45f, 1.5f);
        var opacity = Math.Clamp(1 - puddle.Age / Puddle.Duration, 0, 1);
        canvas.FillColor = Color.FromRgba(0.32f, 0.72f, 0.38f, opacity);
        canvas.FillEllipse(point.X - 15 * size, point.Y + 2 * size, 30 * size, 8 * size);
        canvas.FillColor = Color.FromRgba(0.62f, 0.86f, 0.55f, opacity * 0.65f);
        canvas.FillEllipse(point.X - 7 * size, point.Y + 3 * size, 10 * size, 3 * size);
    }

    private void DrawArrow(ICanvas canvas, RectF bounds, float scale, Arrow arrow)
    {
        var start = ToScreen(arrow.X, arrow.Y, 0, bounds, scale);
        var end = ToScreen(arrow.X + arrow.VelocityX * 0.08f,
            arrow.Y + arrow.VelocityY * 0.08f, 0, bounds, scale);
        canvas.StrokeColor = Color.FromArgb("#62564C");
        canvas.StrokeSize = 3 * PerspectiveScale(arrow.X, arrow.Y);
        canvas.DrawLine(start, end);
        canvas.FillColor = Color.FromArgb("#6D7A7A");
        var size = 3 * PerspectiveScale(arrow.X, arrow.Y);
        canvas.FillEllipse(end.X - size, end.Y - size, size * 2, size * 2);
    }

    private void DrawPlayer(ICanvas canvas, RectF bounds, float scale)
    {
        var point = ToScreen(_playerX, _playerY, 0, bounds, scale);
        var size = PerspectiveScale(_playerX, _playerY);
        var bob = MathF.Sin(_animationTime * 5) * 1.5f * size;
        var inputMagnitude = MathF.Sqrt(_moveHorizontal * _moveHorizontal + _moveVertical * _moveVertical);
        var legSwing = MathF.Sin(_animationTime * 12) * 4 * size * Math.Min(inputMagnitude, 1);
        var leftFootLift = MathF.Max(0, legSwing) * 0.45f;
        var rightFootLift = MathF.Max(0, -legSwing) * 0.45f;
        canvas.FillColor = Color.FromArgb("#65776F");
        canvas.FillEllipse(point.X - 13 * size, point.Y + 2 * size, 26 * size, 7 * size);

        canvas.StrokeColor = Color.FromArgb("#40645D");
        canvas.StrokeSize = 3 * size;
        canvas.DrawLine(point.X - 3 * size, point.Y - 9 * size + bob,
            point.X - 4 * size - legSwing, point.Y + 1 * size - leftFootLift);
        canvas.DrawLine(point.X + 3 * size, point.Y - 9 * size + bob,
            point.X + 4 * size + legSwing, point.Y + 1 * size - rightFootLift);
        canvas.DrawLine(point.X - 7 * size, point.Y - 20 * size + bob,
            point.X - 11 * size, point.Y - 11 * size + bob);
        canvas.DrawLine(point.X + 7 * size, point.Y - 20 * size + bob,
            point.X + 11 * size, point.Y - 11 * size + bob);

        canvas.FillColor = Color.FromArgb("#7EC9BC");
        canvas.FillEllipse(point.X - 9 * size, point.Y - 25 * size + bob,
            18 * size, 20 * size);
        canvas.FillColor = Color.FromArgb("#F1C6A7");
        canvas.FillEllipse(point.X - 6 * size, point.Y - 38 * size + bob,
            12 * size, 13 * size);
        canvas.FillColor = Color.FromArgb("#48564F");
        canvas.FillEllipse(point.X - 6 * size, point.Y - 39 * size + bob,
            12 * size, 5 * size);
        var facing = ToScreen(_playerX + _facingX * 40, _playerY + _facingY * 40, 0, bounds, scale);
        var facingSide = Math.Sign(facing.X - point.X);
        canvas.FillColor = Color.FromArgb("#48564F");
        canvas.FillEllipse(point.X + facingSide * 2 * size - size,
            point.Y - 32 * size + bob, 2 * size, 2 * size);
    }

    private void DrawHud(ICanvas canvas, RectF bounds)
    {
        canvas.FillColor = Color.FromArgb("#F4F1E8");
        canvas.FillRectangle(12, 12, Math.Min(bounds.Width - 24, 246), 90);
        canvas.FontColor = Color.FromArgb("#48564F");
        canvas.FontSize = 15;
        canvas.DrawString("LITTLE BLOCKS", 22, 17, 220, 22, HorizontalAlignment.Left, VerticalAlignment.Center);
        canvas.FontSize = 12;
        canvas.DrawString($"Health  {_hitPoints:N0}", 22, 41, 210, 18, HorizontalAlignment.Left, VerticalAlignment.Center);
        canvas.DrawString($"Friends  {_friends.Count(friend => friend.Following)}", 22, 59, 210, 18,
            HorizontalAlignment.Left, VerticalAlignment.Center);
        canvas.DrawString($"Snails killed  {_snailsKilled:N0}", 22, 77, 210, 18,
            HorizontalAlignment.Left, VerticalAlignment.Center);

        if (_messageTime > 0)
        {
            DrawLabel(canvas, _message, 16, bounds.Height - 202, bounds.Width - 32, 42, 12);
        }

        var stick = new PointF(88, bounds.Height - 100);
        canvas.FillColor = Color.FromArgb("#D9E4DC");
        canvas.FillEllipse(stick.X - 58, stick.Y - 58, 116, 116);
        canvas.StrokeColor = Color.FromArgb("#819188");
        canvas.StrokeSize = 2;
        canvas.DrawEllipse(stick.X - 58, stick.Y - 58, 116, 116);
        canvas.FillColor = Color.FromArgb("#A9BDB1");
        canvas.FillEllipse(stick.X - 20 + _moveHorizontal * 20,
            stick.Y - 20 - _moveVertical * 20, 40, 40);

        var talk = new RectF(bounds.Width - 116, bounds.Height - 148, 100, 92);
        canvas.FillColor = Color.FromArgb("#F4D390");
        canvas.FillEllipse(talk.X, talk.Y, talk.Width, talk.Height);
        canvas.FontColor = Color.FromArgb("#554C43");
        canvas.FontSize = 14;
        canvas.DrawString("TALK", talk.X, talk.Y + 30, talk.Width, 30,
            HorizontalAlignment.Center, VerticalAlignment.Center);
    }

    private static void DrawLabel(ICanvas canvas, string text, float x, float y, float width, float height, float fontSize)
    {
        canvas.FillColor = Color.FromArgb("#F4F1E8");
        canvas.FillRectangle(x, y, width, height);
        canvas.FontColor = Color.FromArgb("#48564F");
        canvas.FontSize = fontSize;
        canvas.DrawString(text, x + 4, y + 2, width - 8, height - 4,
            HorizontalAlignment.Center, VerticalAlignment.Center);
    }

    private PointF ToScreen(float x, float y, float elevation, RectF bounds, float scale)
    {
        var deltaX = x - _playerX;
        var deltaY = y - _playerY;
        var lateral = (deltaX - deltaY) * CameraAxis;
        var forward = (deltaX + deltaY) * CameraAxis;
        var depth = CameraPitchCos * (CameraDistance + forward) +
            CameraPitchSin * (CameraHeight - elevation);
        var cameraUp = CameraPitchSin * (CameraDistance + forward) +
            CameraPitchCos * (elevation - CameraHeight);
        depth = Math.Max(CameraNearPlane, depth);
        return new PointF(
            bounds.Width / 2 + CameraFocalLength * lateral / depth,
            bounds.Height * 0.52f - CameraFocalLength * cameraUp / depth);
    }

    private PointF ToScreenFromCameraSpace(float lateral, float forward, float elevation, RectF bounds)
    {
        var x = _playerX + CameraAxis * (lateral + forward);
        var y = _playerY + CameraAxis * (forward - lateral);
        return ToScreen(x, y, elevation, bounds, 1);
    }

    private float PerspectiveScale(float x, float y)
    {
        var forward = ((x - _playerX) + (y - _playerY)) * CameraAxis;
        var depth = CameraPitchCos * (CameraDistance + forward) +
            CameraPitchSin * CameraHeight;
        return Math.Clamp((CameraDistance / CameraPitchCos) / Math.Max(CameraNearPlane, depth), 0.45f, 2.5f);
    }

    private float ForwardDistance(float x, float y)
    {
        return ((x - _playerX) + (y - _playerY)) * CameraAxis;
    }

    private float MovementMagnitude =>
        Math.Min(1, MathF.Sqrt(_moveHorizontal * _moveHorizontal + _moveVertical * _moveVertical));

    private void TryToppleTower()
    {
        if (MovementMagnitude <= 0.15f)
        {
            return;
        }

        var impactX = _facingX;
        var impactY = _facingY;
        foreach (var tower in _chunks.Values.SelectMany(chunk => chunk.Towers))
        {
            var deltaX = tower.X - _playerX;
            var deltaY = tower.Y - _playerY;
            var distance = MathF.Sqrt(deltaX * deltaX + deltaY * deltaY);
            if (tower.Collapsed ||
                distance > (82 + 26) / 2f + 4 ||
                distance == 0 ||
                (deltaX * impactX + deltaY * impactY) / distance < 0.65f)
            {
                continue;
            }

            CollapseTower(tower, impactX, impactY);
            break;
        }
    }

    private void CollapseTower(Tower tower, float impactX, float impactY)
    {
        if (_towerPhysics.Remove(tower, out var collider))
        {
            _physics.RemoveStaticBox(collider);
            foreach (var chunkPhysics in _chunkPhysics.Values)
            {
                if (chunkPhysics.Remove(collider))
                {
                    break;
                }
            }
        }

        tower.Collapsed = true;
        var chunk = _chunks.First(pair => pair.Value.Towers.Contains(tower)).Key;
        var pieces = tower.Levels + 5;
        for (var index = 0; index < pieces; index++)
        {
            var angle = index * 2.39996f + tower.X * 0.013f + tower.Y * 0.017f;
            var heightRatio = index / (float)Math.Max(1, pieces - 1);
            var scatter = 20 + heightRatio * 35;
            var force = 35 + heightRatio * 110;
            var width = index < tower.Levels ? 62 : index == tower.Levels ? 84 : 18;
            var depth = index < tower.Levels ? 62 : index == tower.Levels ? 84 : 18;
            var height = index < tower.Levels ? 20 : 14;
            var elevation = index < tower.Levels ? index * 20 : tower.Levels * 20;
            var velocity = new Vector3(
                impactX * force + MathF.Cos(angle) * scatter,
                8 + heightRatio * 55,
                impactY * force + MathF.Sin(angle) * scatter);
            var body = _physics.AddDynamicBox(
                tower.X, tower.Y, width, depth, height, elevation, velocity);
            _fallenBlocks.Add(new FallenBlock(body, chunk, tower.ColorIndex, width, depth, height,
                tower.X, tower.Y, elevation));
        }

        SoundEffectRequested?.Invoke(GameSoundEffect.TowerCollapse);
        Say("The tower tumbles into a shower of blocks!");
    }

    private void UpdateTowers(float elapsed)
    {
        foreach (var tower in _chunks.Values.SelectMany(chunk => chunk.Towers))
        {
            if (tower.Collapsed || Distance(_playerX, _playerY, tower.X, tower.Y) > TowerRange)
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

    private void FireArrow(Tower tower)
    {
        var distance = Distance(_playerX, _playerY, tower.X, tower.Y);
        var flightTime = Math.Clamp(distance / 360f, 0.8f, 2.5f);
        var targetX = _playerX + _facingX * MovementMagnitude * WalkSpeed * flightTime * 0.8f;
        var targetY = _playerY + _facingY * MovementMagnitude * WalkSpeed * flightTime * 0.8f;
        _arrows.Add(new Arrow(tower.X, tower.Y,
            (targetX - tower.X) / flightTime,
            (targetY - tower.Y) / flightTime));
        SoundEffectRequested?.Invoke(GameSoundEffect.ArrowLaunch);
    }

    private void UpdateArrows(float elapsed)
    {
        for (var index = _arrows.Count - 1; index >= 0; index--)
        {
            var arrow = _arrows[index];
            arrow.X += arrow.VelocityX * elapsed;
            arrow.Y += arrow.VelocityY * elapsed;
            arrow.Age += elapsed;
            if (arrow.Age > 0.15f && Distance(arrow.X, arrow.Y, _playerX, _playerY) < 28)
            {
                _hitPoints = Math.Max(0, _hitPoints - 100);
                Say("An arrow clipped you!");
                SoundEffectRequested?.Invoke(GameSoundEffect.PlayerImpact);
                _arrows.RemoveAt(index);
            }
            else if (arrow.Age > 4)
            {
                _arrows.RemoveAt(index);
            }
        }
    }

    private void UpdateSnails(float elapsed)
    {
        foreach (var pair in _snails.ToArray())
        {
            var snail = pair.Value;
            if (Distance(_playerX, _playerY, snail.X, snail.Y) < 30)
            {
                _snails.Remove(pair.Key);
                _killedSnailRegions.Add(pair.Key);
                _puddles.Add(new Puddle(snail.X, snail.Y));
                _snailsKilled++;
                continue;
            }

            var deltaX = snail.TargetX - snail.X;
            var deltaY = snail.TargetY - snail.Y;
            var distance = MathF.Sqrt(deltaX * deltaX + deltaY * deltaY);
            if (distance < 1)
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

    private void UpdatePuddles(float elapsed)
    {
        for (var index = _puddles.Count - 1; index >= 0; index--)
        {
            var puddle = _puddles[index];
            puddle.Age += elapsed;
            if (puddle.Age >= Puddle.Duration)
            {
                _puddles.RemoveAt(index);
            }
        }
    }

    private void UpdateFollowers(float elapsed)
    {
        var followers = _friends.Where(friend => friend.Following).ToArray();
        for (var index = 0; index < followers.Length; index++)
        {
            var side = index % 2 == 0 ? -1 : 1;
            var targetX = _playerX - _facingX * (50 + index * 18) - _facingY * side * 32;
            var targetY = _playerY - _facingY * (50 + index * 18) + _facingX * side * 32;
            var friend = followers[index];
            var amount = Math.Min(1, elapsed * 3.2f);
            friend.X += (targetX - friend.X) * amount;
            friend.Y += (targetY - friend.Y) * amount;
        }
    }

    private void Say(string text)
    {
        _message = text;
        _messageTime = 4;
    }

    private static float Distance(float firstX, float firstY, float secondX, float secondY)
    {
        var deltaX = firstX - secondX;
        var deltaY = firstY - secondY;
        return MathF.Sqrt(deltaX * deltaX + deltaY * deltaY);
    }

    private enum RenderItemKind
    {
        Block,
        Tower,
        FallenBlock,
        Friend,
        Puddle,
        Snail,
        Arrow,
        Player
    }

    private readonly record struct RenderItem(
        float Forward,
        RenderItemKind Kind,
        float X = 0,
        float Y = 0,
        float Width = 0,
        float Depth = 0,
        float Height = 0,
        float Elevation = 0,
        int ColorIndex = 0,
        int Levels = 0,
        FallenBlock? FallenBlock = null,
        Friend? Friend = null,
        Puddle? Puddle = null,
        Snail? Snail = null,
        Arrow? Arrow = null);

    private sealed class WorldChunk(
        float centerX,
        float centerY,
        int colorIndex,
        bool isCastle,
        List<Tower> towers,
        List<Decoration> decorations)
    {
        public float CenterX { get; } = centerX;
        public float CenterY { get; } = centerY;
        public int ColorIndex { get; } = colorIndex;
        public bool IsCastle { get; } = isCastle;
        public List<Tower> Towers { get; } = towers;
        public List<Decoration> Decorations { get; } = decorations;
    }

    private sealed class Tower(float x, float y, int levels, int colorIndex, float shotTimer)
    {
        public float X { get; } = x;
        public float Y { get; } = y;
        public int Levels { get; } = levels;
        public int ColorIndex { get; } = colorIndex;
        public float ShotTimer { get; set; } = shotTimer;
        public bool Collapsed { get; set; }
    }

    private sealed class FallenBlock(
        BodyHandle body,
        (int X, int Y) chunk,
        int colorIndex,
        float width,
        float depth,
        float height,
        float x,
        float y,
        float elevation)
    {
        public BodyHandle Body { get; } = body;
        public (int X, int Y) Chunk { get; } = chunk;
        public int ColorIndex { get; } = colorIndex;
        public float Width { get; } = width;
        public float Depth { get; } = depth;
        public float Height { get; } = height;
        public float X = x;
        public float Y = y;
        public float Elevation = elevation;
    }

    private sealed class Decoration(float x, float y, float width, float depth, int levels, int colorIndex)
    {
        public float X { get; } = x;
        public float Y { get; } = y;
        public float Width { get; } = width;
        public float Depth { get; } = depth;
        public int Levels { get; } = levels;
        public int ColorIndex { get; } = colorIndex;
    }

    private sealed class Arrow(float x, float y, float velocityX, float velocityY)
    {
        public float X = x;
        public float Y = y;
        public float VelocityX { get; } = velocityX;
        public float VelocityY { get; } = velocityY;
        public float Age;
    }

    private sealed class Friend(string name, string attitude, float x, float y, Color color)
    {
        public string Name { get; } = name;
        public string Attitude { get; } = attitude;
        public float X = x;
        public float Y = y;
        public Color Color { get; } = color;
        public bool Following;
    }

    private sealed class Puddle(float x, float y)
    {
        public const float Duration = 2;

        public float X { get; } = x;
        public float Y { get; } = y;
        public float Age;
    }

    private sealed class Snail
    {
        private readonly Random _random;
        private readonly float _minX;
        private readonly float _minY;
        private readonly float _maxX;
        private readonly float _maxY;

        public Snail(float minX, float minY, float maxX, float maxY, Color shellColor, int seed)
        {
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
}
