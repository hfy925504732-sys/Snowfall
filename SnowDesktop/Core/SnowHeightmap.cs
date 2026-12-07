using SkiaSharp;

namespace SnowDesktop.Core;

/// <summary>
/// 窗口顶部未被上层遮挡的有效水平线段（物理像素坐标，相对于画布原点）。
/// </summary>
internal readonly struct VisibleSegment
{
    public readonly float StartX;
    public readonly float EndX;

    public VisibleSegment(float startX, float endX)
    {
        StartX = startX;
        EndX = endX;
    }

    public float Length => EndX - StartX;
}

/// <summary>
/// 一维高度数组积雪数据结构（每 3 像素一格），内置 Cellular Automata 平滑塌落算法。
/// 全程复用缓冲区，渲染与物理更新零 GC 分配。
/// </summary>
internal sealed class SnowHeightmap
{
    public const int CellSize = 3;
    private const float MaxSlope = 1.55f;
    private const float FlowFactor = 0.34f;
    private const float EdgeDecayThreshold = 2.5f;

    private float[] _heights;
    private int _cellCount;
    private bool _relaxDirection;

    public float OriginX { get; private set; }
    public float SurfaceY { get; private set; }
    public int WidthPixels { get; private set; }
    public float MaxHeight { get; private set; }
    public int CellCount => _cellCount;
    public bool HasSnow { get; private set; }

    public SnowHeightmap(int initialCapacityCells = 256)
    {
        _heights = new float[Math.Max(16, initialCapacityCells)];
    }

    /// <summary>
    /// 重置并复用当前高度图对象，仅在宽度超出当前容量时扩容。
    /// </summary>
    public void Reset(float originX, float surfaceY, int widthPixels, float maxHeight)
    {
        OriginX = originX;
        SurfaceY = surfaceY;
        WidthPixels = Math.Max(0, widthPixels);
        MaxHeight = maxHeight;

        _cellCount = Math.Max(0, (WidthPixels + CellSize - 1) / CellSize);
        if (_cellCount > _heights.Length)
        {
            int newCap = Math.Max(_cellCount, _heights.Length * 2);
            _heights = new float[newCap];
        }

        if (_cellCount > 0)
        {
            Array.Clear(_heights, 0, _cellCount);
        }

        HasSnow = false;
    }

    /// <summary>
    /// 水平微调/伸缩时保留原世界坐标上的积雪（用于 Dock 栏悬停图标放大导致的宽度变化，避免误清雪）。
    /// </summary>
    public void ResizePreservingSnow(float newOriginX, float newSurfaceY, int newWidthPixels, float maxHeight)
    {
        int newWidth = Math.Max(0, newWidthPixels);
        int newCellCount = Math.Max(0, (newWidth + CellSize - 1) / CellSize);
        if (!HasSnow || _cellCount <= 0 || newCellCount <= 0)
        {
            Reset(newOriginX, newSurfaceY, newWidth, maxHeight);
            return;
        }

        // 计算新旧原点的格子偏移，原地搬移已有高度数据（仅在扩容时分配）
        int cellShift = (int)MathF.Round((OriginX - newOriginX) / CellSize);
        if (newCellCount > _heights.Length)
        {
            int newCap = Math.Max(newCellCount, _heights.Length * 2);
            var resized = new float[newCap];
            for (int i = 0; i < _cellCount; i++)
            {
                int dst = i + cellShift;
                if ((uint)dst < (uint)newCellCount)
                {
                    resized[dst] = _heights[i];
                }
            }
            _heights = resized;
        }
        else if (cellShift > 0)
        {
            // 向右移：从后往前复制防覆盖
            for (int dst = newCellCount - 1; dst >= 0; dst--)
            {
                int src = dst - cellShift;
                _heights[dst] = (uint)src < (uint)_cellCount ? _heights[src] : 0f;
            }
        }
        else if (cellShift < 0)
        {
            // 向左移：从前往后复制防覆盖
            for (int dst = 0; dst < newCellCount; dst++)
            {
                int src = dst - cellShift;
                _heights[dst] = (uint)src < (uint)_cellCount ? _heights[src] : 0f;
            }
        }
        else if (newCellCount > _cellCount)
        {
            Array.Clear(_heights, _cellCount, newCellCount - _cellCount);
        }

        OriginX = newOriginX;
        SurfaceY = newSurfaceY;
        WidthPixels = newWidth;
        MaxHeight = maxHeight;
        _cellCount = newCellCount;
    }

    /// <summary>
    /// 仅更新高度上限（例如切换雪量档位时），保留已有积雪。
    /// </summary>
    public void UpdateMaxHeight(float maxHeight)
    {
        MaxHeight = maxHeight;
    }

    /// <summary>
    /// 清空全部积雪。
    /// </summary>
    public void Clear()
    {
        if (_cellCount > 0)
        {
            Array.Clear(_heights, 0, _cellCount);
        }
        HasSnow = false;
    }

    /// <summary>
    /// 读取指定格子的积雪高度。
    /// </summary>
    public float GetCellHeight(int index)
    {
        if ((uint)index >= (uint)_cellCount)
        {
            return 0f;
        }
        return _heights[index];
    }

    /// <summary>
    /// 计算指定格子对应的画布 X 坐标中心。
    /// </summary>
    public float GetCellWorldX(int index) => OriginX + (index + 0.5f) * CellSize;

    /// <summary>
    /// 查询画布 X 坐标对应的当前积雪表面 Y 坐标（越小越靠上）。
    /// </summary>
    public float GetSnowTopY(float worldX)
    {
        int idx = WorldXToCell(worldX);
        if ((uint)idx >= (uint)_cellCount)
        {
            return SurfaceY;
        }
        return SurfaceY - _heights[idx];
    }

    /// <summary>
    /// 在指定画布 X 位置堆积雪量，并向左右邻格轻微扩散形成柔和堆叠。
    /// </summary>
    public void Deposit(float worldX, float amount)
    {
        if (_cellCount <= 0 || amount <= 0f)
        {
            return;
        }

        int idx = WorldXToCell(worldX);
        if ((uint)idx >= (uint)_cellCount)
        {
            return;
        }

        AddToCell(idx, amount * 0.62f);
        if (idx > 0)
        {
            AddToCell(idx - 1, amount * 0.19f);
        }
        if (idx + 1 < _cellCount)
        {
            AddToCell(idx + 1, amount * 0.19f);
        }

        HasSnow = true;
    }

    /// <summary>
    /// 从指定格子刮走一部分积雪，返回实际刮走的高度值（用于鼠标扫雪）。
    /// </summary>
    public float RemoveAtCell(int index, float amount)
    {
        if ((uint)index >= (uint)_cellCount || amount <= 0f)
        {
            return 0f;
        }

        float current = _heights[index];
        if (current <= 0.05f)
        {
            return 0f;
        }

        float removed = MathF.Min(current, amount);
        _heights[index] = current - removed;
        return removed;
    }

    /// <summary>
    /// 将指定格子削减至目标高度以下，返回削减掉的雪量（用于推雪车铲雪）。
    /// </summary>
    public float TrimCellTo(int index, float targetHeight)
    {
        if ((uint)index >= (uint)_cellCount)
        {
            return 0f;
        }

        float current = _heights[index];
        if (current <= targetHeight)
        {
            return 0f;
        }

        float removed = current - targetHeight;
        _heights[index] = targetHeight;
        return removed;
    }

    /// <summary>
    /// 统计当前高度图的平均厚度与最大厚度（用于自动推雪车触发判定）。
    /// </summary>
    public void GetStats(out float averageHeight, out float maxHeight)
    {
        if (!HasSnow || _cellCount <= 0)
        {
            averageHeight = 0f;
            maxHeight = 0f;
            return;
        }

        float sum = 0f;
        float max = 0f;
        for (int i = 0; i < _cellCount; i++)
        {
            float h = _heights[i];
            sum += h;
            if (h > max) max = h;
        }

        averageHeight = sum / _cellCount;
        maxHeight = max;
    }

    /// <summary>
    /// 查询某个 X 坐标附近半径内的平均积雪厚度。
    /// </summary>
    public float GetLocalAverageHeight(float worldX, float radiusPixels)
    {
        if (!HasSnow || _cellCount <= 0)
        {
            return 0f;
        }

        int minCell = Math.Clamp(WorldXToCell(worldX - radiusPixels), 0, _cellCount - 1);
        int maxCell = Math.Clamp(WorldXToCell(worldX + radiusPixels), 0, _cellCount - 1);
        float sum = 0f;
        int count = 0;
        for (int i = minCell; i <= maxCell; i++)
        {
            sum += _heights[i];
            count++;
        }

        return count > 0 ? sum / count : 0f;
    }

    /// <summary>
    /// 消耗某个区域内的积雪（用于堆雪人或小人团雪球），返回消耗总量。
    /// </summary>
    public float ConsumeArea(float worldX, float radiusPixels, float peakReduction)
    {
        if (!HasSnow || _cellCount <= 0 || radiusPixels <= 0f)
        {
            return 0f;
        }

        int minCell = Math.Clamp(WorldXToCell(worldX - radiusPixels), 0, _cellCount - 1);
        int maxCell = Math.Clamp(WorldXToCell(worldX + radiusPixels), 0, _cellCount - 1);
        float totalRemoved = 0f;

        for (int i = minCell; i <= maxCell; i++)
        {
            float cx = GetCellWorldX(i);
            float dist = MathF.Abs(cx - worldX);
            if (dist >= radiusPixels) continue;

            float weight = 1f - (dist / radiusPixels);
            totalRemoved += RemoveAtCell(i, peakReduction * weight);
        }

        return totalRemoved;
    }

    /// <summary>
    /// Cellular Automata 平滑塌落（休止角松弛）：每帧执行一次交替方向扫描，
    /// 使积雪自然形成圆润丘陵，同时在窗口两端自然收薄避免生硬直角。
    /// </summary>
    public void Relax(bool taperEdges)
    {
        if (!HasSnow || _cellCount < 2)
        {
            return;
        }

        float maxFound = 0f;
        bool leftToRight = _relaxDirection;
        _relaxDirection = !_relaxDirection;

        if (leftToRight)
        {
            for (int i = 0; i < _cellCount - 1; i++)
            {
                RelaxPair(i, i + 1);
                if (_heights[i] > maxFound) maxFound = _heights[i];
            }
            if (_heights[_cellCount - 1] > maxFound) maxFound = _heights[_cellCount - 1];
        }
        else
        {
            for (int i = _cellCount - 2; i >= 0; i--)
            {
                RelaxPair(i, i + 1);
                if (_heights[i + 1] > maxFound) maxFound = _heights[i + 1];
            }
            if (_heights[0] > maxFound) maxFound = _heights[0];
        }

        // 窗口两端边缘自然滑落收薄，避免积雪像方砖一样悬在边角
        if (taperEdges && _cellCount >= 4)
        {
            if (_heights[0] > EdgeDecayThreshold) _heights[0] *= 0.90f;
            if (_heights[1] > EdgeDecayThreshold * 1.4f) _heights[1] *= 0.96f;
            if (_heights[_cellCount - 1] > EdgeDecayThreshold) _heights[_cellCount - 1] *= 0.90f;
            if (_heights[_cellCount - 2] > EdgeDecayThreshold * 1.4f) _heights[_cellCount - 2] *= 0.96f;
        }

        if (maxFound < 0.15f)
        {
            HasSnow = false;
        }
    }

    /// <summary>
    /// 将整条高度图写入复用的填充路径与冷光高光轮廓路径（适用于屏幕底部）。
    /// </summary>
    public void AppendToPaths(SKPath fillPath, SKPath highlightPath)
    {
        if (!HasSnow || _cellCount < 2)
        {
            return;
        }

        AppendRangeToPaths(fillPath, highlightPath, 0, _cellCount - 1);
    }

    /// <summary>
    /// 仅针对未被上层窗口遮挡的可见线段，将积雪轮廓写入复用的路径（零 GC）。
    /// </summary>
    public void AppendVisibleSegmentsToPaths(
        SKPath fillPath,
        SKPath highlightPath,
        List<VisibleSegment> segments)
    {
        if (!HasSnow || _cellCount < 2 || segments.Count == 0)
        {
            return;
        }

        for (int s = 0; s < segments.Count; s++)
        {
            var seg = segments[s];
            int startCell = Math.Clamp(WorldXToCell(seg.StartX), 0, _cellCount - 1);
            int endCell = Math.Clamp(WorldXToCell(seg.EndX), 0, _cellCount - 1);
            if (endCell - startCell < 1)
            {
                continue;
            }

            AppendRangeToPaths(fillPath, highlightPath, startCell, endCell);
        }
    }

    public int WorldXToCell(float worldX) => (int)MathF.Floor((worldX - OriginX) / CellSize);

    private void AddToCell(int index, float delta)
    {
        // 引入平滑有机波浪上限，避免积满时削成死板的平顶白板，呈现自然蓬松的奶油雪丘轮廓
        float wave = 0.5f + 0.5f * MathF.Sin(index * 0.13f + 0.7f) * MathF.Cos(index * 0.055f);
        float localMax = MaxHeight * (0.68f + 0.32f * wave);
        float next = _heights[index] + delta;
        _heights[index] = next > localMax ? localMax : next;
    }

    private void RelaxPair(int a, int b)
    {
        float ha = _heights[a];
        float hb = _heights[b];
        float diff = ha - hb;

        if (diff > MaxSlope)
        {
            float transfer = (diff - MaxSlope) * FlowFactor;
            _heights[a] = ha - transfer;
            _heights[b] = hb + transfer;
        }
        else if (diff < -MaxSlope)
        {
            float transfer = (-diff - MaxSlope) * FlowFactor;
            _heights[a] = ha + transfer;
            _heights[b] = hb - transfer;
        }
    }

    /// <summary>
    /// 将 [startCell, endCell] 中连续有雪的区段以二次贝塞尔曲线平滑写入路径。
    /// </summary>
    private void AppendRangeToPaths(SKPath fillPath, SKPath highlightPath, int startCell, int endCell)
    {
        const float minVisibleHeight = 0.35f;
        float baseY = SurfaceY + 1.2f; // 略微下压 1.2px，确保与窗口顶边严丝合缝无漏缝

        int i = startCell;
        while (i <= endCell)
        {
            // 跳过无雪空白段
            while (i <= endCell && _heights[i] < minVisibleHeight)
            {
                i++;
            }

            if (i > endCell)
            {
                break;
            }

            int runStart = i;
            while (i <= endCell && _heights[i] >= minVisibleHeight)
            {
                i++;
            }
            int runEnd = i - 1;

            // 向左右各扩 1 格作为自然落脚点，让雪堆边缘平滑贴地
            float leftFootX = OriginX + Math.Max(startCell, runStart - 1) * CellSize;
            float rightFootX = OriginX + (Math.Min(endCell, runEnd + 1) + 1) * CellSize;

            fillPath.MoveTo(leftFootX, baseY);
            highlightPath.MoveTo(leftFootX, SurfaceY);

            float prevX = leftFootX;
            float prevY = SurfaceY;

            for (int c = runStart; c <= runEnd; c++)
            {
                float cx = OriginX + (c + 0.5f) * CellSize;
                float cy = SurfaceY - _heights[c];

                float midX = (prevX + cx) * 0.5f;
                float midY = (prevY + cy) * 0.5f;

                fillPath.QuadTo(prevX, prevY, midX, midY);
                highlightPath.QuadTo(prevX, prevY, midX, midY);

                prevX = cx;
                prevY = cy;
            }

            // 平滑收尾至右侧落脚点
            fillPath.QuadTo(prevX, prevY, rightFootX, baseY);
            fillPath.Close();

            highlightPath.QuadTo(prevX, prevY, rightFootX, SurfaceY);
        }
    }
}
