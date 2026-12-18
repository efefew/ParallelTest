using ILGPU;
using ILGPU.Algorithms;
using ILGPU.Runtime;

// Плоское представление StageInDivision для передачи в видеопамять
public struct GpuStagePoint
{
    public double TemperatureIn;
    public double TemperatureOut;
    public double HeatLoad;
    public double HeatCapacity;
    public double WaterEquivalent;
}

// Плоское представление ExternalUtility для передачи в видеопамять
public struct GpuExternalUtility
{
    public double TemperatureIn;
    public double TemperatureOut;
    public double HeatTransferCoefficient;
    public double Cost;
}

// Параметры расчета из ConfigEBST и утилит
public struct GpuConfig
{
    public double MinDeltaT;
    public double CGamma;
    public int Years;
    public double CostExponent;
    public double CostCoeff;
    public GpuExternalUtility Heater;
    public GpuExternalUtility Cooler;
}

public static class GpuHeatTransferSolver
{
    private const double TOLERANCE = 1e-5;
    private const double TOLERANCE_DECOMPOSITION = 0.0000001;

    /// <summary>
    /// Параллельный расчет затрат на теплообмен на видеокарте (GPU) с использованием ILGPU
    /// </summary>
    public static double RunParallelGpu(DataMilp data)
    {
        // 1. Собираем все горячие и холодные точки в одномерные массивы структур
        List<GpuStagePoint> hotPointsList = new List<GpuStagePoint>();
        for (int s = 0; s < data.HotStreams.Length; s++)
            for (int d = 0; d < data.HotStreams[s].Divisions.Length; d++)
                for (int st = 0; st < data.HotStreams[s].Stages.Length; st++)
                {
                    StageInDivision p = data.HotStreams[s].Divisions[d].Stages[st];
                    hotPointsList.Add(new GpuStagePoint
                    {
                        TemperatureIn = p.TemperatureIn,
                        TemperatureOut = p.TemperatureOut,
                        HeatLoad = p.HeatLoad,
                        HeatCapacity = p.HeatCapacity,
                        WaterEquivalent = p.WaterEquivalent
                    });
                }

        List<GpuStagePoint> coldPointsList = new List<GpuStagePoint>();
        for (int s = 0; s < data.ColdStreams.Length; s++)
            for (int d = 0; d < data.ColdStreams[s].Divisions.Length; d++)
                for (int st = 0; st < data.ColdStreams[s].Stages.Length; st++)
                {
                    StageInDivision p = data.ColdStreams[s].Divisions[d].Stages[st];
                    coldPointsList.Add(new GpuStagePoint
                    {
                        TemperatureIn = p.TemperatureIn,
                        TemperatureOut = p.TemperatureOut,
                        HeatLoad = p.HeatLoad,
                        HeatCapacity = p.HeatCapacity,
                        WaterEquivalent = p.WaterEquivalent
                    });
                }

        GpuStagePoint[] hotPoints = hotPointsList.ToArray();
        GpuStagePoint[] coldPoints = coldPointsList.ToArray();
        int totalCombinations = hotPoints.Length * coldPoints.Length;

        if (totalCombinations == 0) return 0.0;

        // Упаковываем конфигурацию и утилиты
        ExternalUtility heater = data.HotExternalUtilities[Milp.ID_HEATER];
        ExternalUtility cooler = data.ColdExternalUtilities[Milp.ID_COOLER];

        GpuConfig config = new()
        {
            MinDeltaT = data.Ebst.MinDeltaT,
            CGamma = data.Ebst.CGamma,
            Years = data.Ebst.Years,
            CostExponent = data.Ebst.CostExponent,
            CostCoeff = data.Ebst.CostCoeff,
            Heater = new GpuExternalUtility
            {
                TemperatureIn = heater.TemperatureIn,
                TemperatureOut = heater.TemperatureOut,
                HeatTransferCoefficient = heater.HeatTransferCoefficient,
                Cost = heater.Cost
            },
            Cooler = new GpuExternalUtility
            {
                TemperatureIn = cooler.TemperatureIn,
                TemperatureOut = cooler.TemperatureOut,
                HeatTransferCoefficient = cooler.HeatTransferCoefficient,
                Cost = cooler.Cost
            }
        };

        // 2. Инициализация контекста и ускорителя GPU
        using Context context = Context.Create(builder => builder.Default().EnableAlgorithms());
        using Accelerator accelerator = context.GetPreferredDevice(preferCPU: false)
                                               .CreateAccelerator(context);

        // 3. Выделение видеопамяти и копирование входных данных
        using MemoryBuffer1D<GpuStagePoint, Stride1D.Dense> devHotPoints = accelerator.Allocate1D(hotPoints);
        using MemoryBuffer1D<GpuStagePoint, Stride1D.Dense> devColdPoints = accelerator.Allocate1D(coldPoints);
        using MemoryBuffer1D<double, Stride1D.Dense> devCosts = accelerator.Allocate1D<double>(totalCombinations);

        // 4. Компиляция и запуск ядра
        Action<Index1D, ArrayView<GpuStagePoint>, ArrayView<GpuStagePoint>, int, GpuConfig, ArrayView<double>> kernel = accelerator.LoadAutoGroupedStreamKernel<
            Index1D,
            ArrayView<GpuStagePoint>,
            ArrayView<GpuStagePoint>,
            int,
            GpuConfig,
            ArrayView<double>>(HeatTransferKernel);

        kernel(totalCombinations, devHotPoints.View, devColdPoints.View, coldPoints.Length, config, devCosts.View);
        accelerator.Synchronize();

        // 5. Выгрузка результатов и суммирование
        double[] hostCosts = devCosts.GetAsArray1D();
        double totalCost = 0.0;
        for (int i = 0; i < hostCosts.Length; i++)
        {
            totalCost += hostCosts[i];
        }

        return totalCost;
    }

    // =========================================================================
    // ЯДРО ВИДЕОКАРТЫ (Выполняется параллельно для каждой пары Hot x Cold)
    // =========================================================================
    private static void HeatTransferKernel(
        Index1D index,
        ArrayView<GpuStagePoint> hotPoints,
        ArrayView<GpuStagePoint> coldPoints,
        int coldCount,
        GpuConfig cfg,
        ArrayView<double> outputCosts)
    {
        int hotId = index / coldCount;
        int coldId = index % coldCount;

        GpuStagePoint hot = hotPoints[hotId];
        GpuStagePoint cold = coldPoints[coldId];

        outputCosts[index] = CalculateOptimalHeatTransferGpu(cfg, hot, cold);
    }

    private static double CalculateOptimalHeatTransferGpu(GpuConfig cfg, GpuStagePoint hot, GpuStagePoint cold)
    {
        // Вариант EBST1
        if (hot.TemperatureIn - cold.TemperatureIn < cfg.MinDeltaT)
        {
            double cCooler = CalcCoolerCost(cfg, hot, 0.0, hot.TemperatureIn);
            double cHeater = CalcHeaterCost(cfg, cold, 0.0, cold.TemperatureIn);
            return cCooler + cHeater;
        }

        double heatLoadRec = XMath.Min(hot.HeatLoad, cold.HeatLoad);
        double subColdT = GetSubTemperature(cold, heatLoadRec, true);
        double subHotT = GetSubTemperature(hot, heatLoadRec, false);

        double deltaT1 = subHotT - cold.TemperatureIn;
        double deltaT2 = hot.TemperatureIn - subColdT;

        // Вариант EBST2
        if (deltaT1 < cfg.MinDeltaT || deltaT2 < cfg.MinDeltaT)
        {
            if (deltaT2 > deltaT1)
            {
                subHotT = cfg.MinDeltaT + cold.TemperatureIn;
                heatLoadRec = hot.HeatCapacity * (hot.TemperatureIn - subHotT);
                subColdT = GetSubTemperature(cold, heatLoadRec, true);
            }
            else
            {
                subColdT = hot.TemperatureIn - cfg.MinDeltaT;
                heatLoadRec = cold.HeatCapacity * (subColdT - cold.TemperatureIn);
                subHotT = GetSubTemperature(hot, heatLoadRec, false);
            }

            double cRec = CalcRecuperatorCost(cfg, subColdT, subHotT, cold, hot, heatLoadRec);
            double cCooler = CalcCoolerCost(cfg, hot, heatLoadRec, subHotT);
            double cHeater = CalcHeaterCost(cfg, cold, heatLoadRec, subColdT);
            return cRec + cCooler + cHeater;
        }
        // Вариант EBST3
        else if (hot.HeatLoad + TOLERANCE_DECOMPOSITION < cold.HeatLoad)
        {
            double qRec = hot.HeatLoad;
            double sColdT = GetSubTemperature(cold, qRec, true);
            double cRec = CalcRecuperatorCost(cfg, sColdT, hot.TemperatureOut, cold, hot, qRec);
            double cHeater = CalcHeaterCost(cfg, cold, qRec, sColdT);
            return cRec + cHeater;
        }
        // Вариант EBST4
        else if (hot.HeatLoad > cold.HeatLoad + TOLERANCE_DECOMPOSITION)
        {
            double qRec = cold.HeatLoad;
            double sHotT = GetSubTemperature(hot, qRec, false);
            double cRec = CalcRecuperatorCost(cfg, cold.TemperatureOut, sHotT, cold, hot, qRec);
            double cCooler = CalcCoolerCost(cfg, hot, qRec, sHotT);
            return cRec + cCooler;
        }
        // Вариант EBST5
        else
        {
            return CalcRecuperatorCost(cfg, cold.TemperatureOut, hot.TemperatureOut, cold, hot, cold.HeatLoad);
        }
    }

    private static double GetSubTemperature(GpuStagePoint point, double heatLoadRecuperator, bool positive)
    {
        return point.HeatCapacity != 0.0
            ? point.TemperatureIn + (heatLoadRecuperator / point.HeatCapacity) * (positive ? 1.0 : -1.0)
            : point.TemperatureIn;
    }

    private static double GetLmtd(double coldIn, double coldOut, double hotIn, double hotOut)
    {
        double dT1 = hotOut - coldIn;
        double dT2 = hotIn - coldOut;
        return XMath.Abs(dT1 - dT2) < TOLERANCE ? dT1 : (dT1 - dT2) / XMath.Log(dT1 / dT2);
    }

    private static double CalcRecuperatorCost(
        GpuConfig cfg, double subColdT, double subHotT,
        GpuStagePoint cold, GpuStagePoint hot, double heatLoad)
    {
        if (heatLoad < 0.0) return 0.0;

        double deltaT = GetLmtd(subColdT, cold.TemperatureIn, subHotT, hot.TemperatureIn);
        double overallU = 1.0 / (1.0 / cold.WaterEquivalent + 1.0 / hot.WaterEquivalent);

        double area = heatLoad / (deltaT * overallU);
        if (area < 0.0) return 0.0;

        double capitalCost = (cfg.CostCoeff * XMath.Pow(area, cfg.CGamma)) / cfg.Years;
        return (heatLoad != 0.0) ? (capitalCost / XMath.Pow(heatLoad, cfg.CostExponent)) : 0.0;
    }

    private static double CalcHeaterCost(GpuConfig cfg, GpuStagePoint cold, double heatLoadRec, double coldTin)
    {
        double heatLoad = cold.HeatLoad - heatLoadRec;
        if (heatLoad <= 0.0) return 0.0;

        double deltaT = GetLmtd(coldTin, cold.TemperatureOut, cfg.Heater.TemperatureIn, cfg.Heater.TemperatureOut);
        double overallU = 1.0 / (1.0 / cold.WaterEquivalent + 1.0 / cfg.Heater.HeatTransferCoefficient);

        double area = heatLoad / (deltaT * overallU);
        if (area <= 0.0) return 0.0;

        double opCost = heatLoad * cfg.Heater.Cost;
        double capCost = (cfg.CostCoeff * XMath.Pow(area, cfg.CGamma)) / cfg.Years;
        double summCost = opCost + capCost;
        return summCost / XMath.Pow(heatLoad, cfg.CostExponent);
    }

    private static double CalcCoolerCost(GpuConfig cfg, GpuStagePoint hot, double heatLoadRec, double hotTin)
    {
        double heatLoad = hot.HeatLoad - heatLoadRec;
        if (heatLoad <= 0.0) return 0.0;

        double deltaT = GetLmtd(cfg.Cooler.TemperatureOut, cfg.Cooler.TemperatureIn, hot.TemperatureOut, hotTin);
        double overallU = 1.0 / (1.0 / hot.WaterEquivalent + 1.0 / cfg.Cooler.HeatTransferCoefficient);

        double area = heatLoad / (deltaT * overallU);
        if (area <= 0.0) return 0.0;

        double opCost = heatLoad * cfg.Cooler.Cost;
        double capCost = (cfg.CostCoeff * XMath.Pow(area, cfg.CGamma)) / cfg.Years;
        double summCost = opCost + capCost;
        return summCost / XMath.Pow(heatLoad, cfg.CostExponent);
    }
}
