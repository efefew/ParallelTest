using HenSQP;
using NeuralNetwork;
using static ConfigEbst;

internal static partial class Milp
{
    internal static double RunNeuralNetwork(DataMilp data, NeuralNetModel model, DataScaler inScale, DataScaler outScale)
    {
        int hotCount = data.HotStreams.Length;
        int coldCount = data.ColdStreams.Length;

        double totalCost = 0;
        // Последовательные циклы по горячим и холодным потокам вместо плоского Parallel.For
        for (int hStreamId = 0; hStreamId < hotCount; hStreamId++)
        {
            FullEnergyStream hotStream = data.HotStreams[hStreamId];
            int hStagesLen = hotStream.Stages.Length;
            int hDivsLen = hotStream.Divisions.Length;

            for (int cStreamId = 0; cStreamId < coldCount; cStreamId++)
            {
                FullEnergyStream coldStream = data.ColdStreams[cStreamId];
                int cStagesLen = coldStream.Stages.Length;
                int cDivsLen = coldStream.Divisions.Length;

                // Вложенные циклы по стадиям и делениям
                for (int hStageId = 0; hStageId < hStagesLen; hStageId++)
                {
                    for (int hDivId = 0; hDivId < hDivsLen; hDivId++)
                    {
                        for (int cStageId = 0; cStageId < cStagesLen; cStageId++)
                        {
                            for (int cDivId = 0; cDivId < cDivsLen; cDivId++)
                            {
                                Point point = new(hStreamId, hStageId, hDivId, cStreamId, cStageId, cDivId);
                                totalCost += CalculateOptimalHeatTransferNN(data, point, model, inScale, outScale);
                            }
                        }
                    }
                }
            }
        }

        return totalCost;
    }
    internal static double RunParallelCpuNeuralNetwork(DataMilp data, NeuralNetModel model, DataScaler inScale, DataScaler outScale)
    {
        int hotCount = data.HotStreams.Length;
        int coldCount = data.ColdStreams.Length;
        int totalPairs = hotCount * coldCount;

        object lockObj = new();
        double totalCost = 0;
        //Environment.ProcessorCount

        // Параллельный цикл по парам потоков (HotStream x ColdStream)
        Parallel.For(0, totalPairs,
            () => 0.0, // Инициализация локальной суммы для каждого потока CPU
            (pairId, _, localSum) =>
            {
                // Декодируем плоский индекс обратно в ID потоков
                int hStreamId = pairId / coldCount;
                int cStreamId = pairId % coldCount;

                FullEnergyStream hotStream = data.HotStreams[hStreamId];
                FullEnergyStream coldStream = data.ColdStreams[cStreamId];

                int hStagesLen = hotStream.Stages.Length;
                int hDivsLen = hotStream.Divisions.Length;
                int cStagesLen = coldStream.Stages.Length;
                int cDivsLen = coldStream.Divisions.Length;

                // Вложенные циклы по стадиям и делениям выполняются последовательно внутри потока
                for (int hStageId = 0; hStageId < hStagesLen; hStageId++)
                {
                    for (int hDivId = 0; hDivId < hDivsLen; hDivId++)
                    {
                        for (int cStageId = 0; cStageId < cStagesLen; cStageId++)
                        {
                            for (int cDivId = 0; cDivId < cDivsLen; cDivId++)
                            {
                                Point point = new(hStreamId, hStageId, hDivId, cStreamId, cStageId, cDivId);
                                localSum += CalculateOptimalHeatTransferNN(data, point, model, inScale, outScale);
                            }
                        }
                    }
                }

                return localSum; // Возвращаем накопленную сумму потока
            },
            localSum =>
            {
                // Безопасно суммируем результаты потоков в общую переменную (вызывается редко)
                lock (lockObj)
                {
                    totalCost += localSum;
                }
            });

        return totalCost;
    }
    public static double RunParallelCpu(DataMilp data)
    {
        int hotCount = data.HotStreams.Length;
        int coldCount = data.ColdStreams.Length;
        int totalPairs = hotCount * coldCount;

        object lockObj = new();
        double totalCost = 0;
        //Environment.ProcessorCount

        // Параллельный цикл по парам потоков (HotStream x ColdStream)
        Parallel.For(0, totalPairs,
            () => 0.0, // Инициализация локальной суммы для каждого потока CPU
            (pairId, _, localSum) =>
            {
                // Декодируем плоский индекс обратно в ID потоков
                int hStreamId = pairId / coldCount;
                int cStreamId = pairId % coldCount;

                FullEnergyStream hotStream = data.HotStreams[hStreamId];
                FullEnergyStream coldStream = data.ColdStreams[cStreamId];

                int hStagesLen = hotStream.Stages.Length;
                int hDivsLen = hotStream.Divisions.Length;
                int cStagesLen = coldStream.Stages.Length;
                int cDivsLen = coldStream.Divisions.Length;

                // Вложенные циклы по стадиям и делениям выполняются последовательно внутри потока
                for (int hStageId = 0; hStageId < hStagesLen; hStageId++)
                {
                    for (int hDivId = 0; hDivId < hDivsLen; hDivId++)
                    {
                        for (int cStageId = 0; cStageId < cStagesLen; cStageId++)
                        {
                            for (int cDivId = 0; cDivId < cDivsLen; cDivId++)
                            {
                                Point point = new(hStreamId, hStageId, hDivId, cStreamId, cStageId, cDivId);

                                // Вычисляем и сразу суммируем результат, не сохраняя его в список
                                EBST result = CalculateOptimalHeatTransfer(data, point);
                                localSum += result.GetSummCost();
                            }
                        }
                    }
                }

                return localSum; // Возвращаем накопленную сумму потока
            },
            localSum =>
            {
                // Безопасно суммируем результаты потоков в общую переменную (вызывается редко)
                lock (lockObj)
                {
                    totalCost += localSum;
                }
            });

        return totalCost;
    }
    public static double RunHen(DataMilp data)
    {
        int hotCount = data.HotStreams.Length;
        int coldCount = data.ColdStreams.Length;

        double totalCost = 0;

        // Последовательные циклы по горячим и холодным потокам вместо плоского Parallel.For
        for (int hStreamId = 0; hStreamId < hotCount; hStreamId++)
        {
            FullEnergyStream hotStream = data.HotStreams[hStreamId];
            int hStagesLen = hotStream.Stages.Length;
            int hDivsLen = hotStream.Divisions.Length;

            for (int cStreamId = 0; cStreamId < coldCount; cStreamId++)
            {
                FullEnergyStream coldStream = data.ColdStreams[cStreamId];
                int cStagesLen = coldStream.Stages.Length;
                int cDivsLen = coldStream.Divisions.Length;

                // Вложенные циклы по стадиям и делениям
                for (int hStageId = 0; hStageId < hStagesLen; hStageId++)
                {
                    for (int hDivId = 0; hDivId < hDivsLen; hDivId++)
                    {
                        for (int cStageId = 0; cStageId < cStagesLen; cStageId++)
                        {
                            for (int cDivId = 0; cDivId < cDivsLen; cDivId++)
                            {
                                Point point = new(hStreamId, hStageId, hDivId, cStreamId, cStageId, cDivId);
                                totalCost += CalculateOptimalHeatTransferHEN(data, point);
                            }
                        }
                    }
                }
            }
        }

        return totalCost;
    }
    public static double RunParallelHenCpu(DataMilp data)
    {
        int hotCount = data.HotStreams.Length;
        int coldCount = data.ColdStreams.Length;
        int totalPairs = hotCount * coldCount;

        object lockObj = new();
        double totalCost = 0;
        //Environment.ProcessorCount

        // Параллельный цикл по парам потоков (HotStream x ColdStream)
        Parallel.For(0, totalPairs,
            () => 0.0, // Инициализация локальной суммы для каждого потока CPU
            (pairId, _, localSum) =>
            {
                // Декодируем плоский индекс обратно в ID потоков
                int hStreamId = pairId / coldCount;
                int cStreamId = pairId % coldCount;

                FullEnergyStream hotStream = data.HotStreams[hStreamId];
                FullEnergyStream coldStream = data.ColdStreams[cStreamId];

                int hStagesLen = hotStream.Stages.Length;
                int hDivsLen = hotStream.Divisions.Length;
                int cStagesLen = coldStream.Stages.Length;
                int cDivsLen = coldStream.Divisions.Length;

                // Вложенные циклы по стадиям и делениям выполняются последовательно внутри потока
                for (int hStageId = 0; hStageId < hStagesLen; hStageId++)
                {
                    for (int hDivId = 0; hDivId < hDivsLen; hDivId++)
                    {
                        for (int cStageId = 0; cStageId < cStagesLen; cStageId++)
                        {
                            for (int cDivId = 0; cDivId < cDivsLen; cDivId++)
                            {
                                Point point = new(hStreamId, hStageId, hDivId, cStreamId, cStageId, cDivId);
                                localSum += CalculateOptimalHeatTransferHEN(data, point);
                            }
                        }
                    }
                }

                return localSum; // Возвращаем накопленную сумму потока
            },
            localSum =>
            {
                // Безопасно суммируем результаты потоков в общую переменную (вызывается редко)
                lock (lockObj)
                {
                    totalCost += localSum;
                }
            });

        return totalCost;
    }
    public static double RunParallelFullNotReady(DataMilp data)
    {
        int hotCount = data.GetHotLength();
        int coldCount = data.GetColdLength();
        EBST[,] ebsts = new EBST[hotCount, coldCount];
        CalculateEbst(data, ebsts);
        (double summCost, _) = FindMinCost(data, ebsts);

        return summCost;
    }
    private static EBST[,] CalculateEbst(DataMilp data, EBST[,] ebsts)
    {
        int hotStreamCount = data.HotStreams.Length;
        int coldStreamCount = data.ColdStreams.Length;

        int hotCount = data.GetHotLength();
        int coldCount = data.GetColdLength();
        int totalPairs = hotStreamCount * coldStreamCount;

        Parallel.For(0, totalPairs, pairId =>
        {
            int hotStreamId = pairId / coldStreamCount;
            int coldStreamId = pairId % coldStreamCount;

            FullEnergyStream hotStream = data.HotStreams[hotStreamId];
            FullEnergyStream coldStream = data.ColdStreams[coldStreamId];

            int hStagesLen = hotStream.Stages.Length;
            int hDivsLen = hotStream.Divisions.Length;
            int cStagesLen = coldStream.Stages.Length;
            int cDivsLen = coldStream.Divisions.Length;


            for (int hStageId = 0; hStageId < hStagesLen; hStageId++)
            {
                for (int hDivId = 0; hDivId < hDivsLen; hDivId++)
                {
                    for (int cStageId = 0; cStageId < cStagesLen; cStageId++)
                    {
                        for (int cDivId = 0; cDivId < cDivsLen; cDivId++)
                        {
                            Point point = new(hotStreamId, hStageId, hDivId, coldStreamId, cStageId, cDivId);
                            //int hotId = (hotStreamId * hStagesLen + hStageId) * hDivsLen + hDivId;
                            //int coldId = (coldStreamId * cStagesLen + cStageId) * cDivsLen + cDivId;
                            GetIdPoints(data, point, out int hotId, out int coldId);
                            ebsts[hotId, coldId] = CalculateOptimalHeatTransferEbst(data, point);
                        }
                    }
                }
            }
        });

        return ebsts;
    }
    /// <summary>
    /// РЕШЕНИЕ ЗАДАЧИ Mixed-Integer Linear Programming
    /// </summary>
    /// <param name="data">Входящие данные</param>
    /// <returns></returns>
    public static double Run(DataMilp data)
    {
        // ЭТАП 2 РЕШЕНИЕ ЗАДАЧИ MILP
        double summCost = 0;
        int hotCount = data.GetHotLength();
        int coldCount = data.GetColdLength();
        EBST[,] ebsts = new EBST[hotCount, coldCount];
        for (int idHotStream = 0; idHotStream < data.HotStreams.Length; idHotStream++)
            for (int idHotStage = 0; idHotStage < data.HotStreams[idHotStream].Stages.Length; idHotStage++)
                for (int idHotDivision = 0; idHotDivision < data.HotStreams[idHotStream].Divisions.Length; idHotDivision++)
                    for (int idColdStream = 0; idColdStream < data.ColdStreams.Length; idColdStream++)
                        for (int idColdStage = 0; idColdStage < data.ColdStreams[idColdStream].Stages.Length; idColdStage++)
                            for (int idColdDivision = 0; idColdDivision < data.ColdStreams[idColdStream].Divisions.Length; idColdDivision++)
                            {
                                Point p = new(idHotStream, idHotStage, idHotDivision, idColdStream, idColdStage, idColdDivision);
                                GetIdPoints(data, p, out int idHot, out int idCold);
                                ebsts[idHot, idCold] = CalculateOptimalHeatTransfer(data, p);
                                double cost = ebsts[idHot, idCold].GetSummCost();
                                if (double.IsNaN(cost) || double.IsInfinity(cost))
                                    Message.Error($"Error: cost of {p} is {cost}");
                                summCost += cost;
                            }
        return summCost;
    }
    /// <summary>
    /// НАХОЖДЕНИЕ ОПТИМАЛЬНЫХ ОЦЕНОК НА ТЕПЛООБМЕН ПАРЫ ПОТОКОВ
    /// </summary>
    /// <param name="data">Входящие данные</param>
    /// <param name="hotPoint">Горячая точка, потенциально, для рекуператора</param>
    /// <param name="coldPoint">Холодная точка, потенциально, для рекуператора</param>
    /// <param name="ebst">Элементарный блок системы теплообмена</param>
    private static void CalculateOptimalHeatTransfer(DataMilp data, StageInDivision hotPoint, StageInDivision coldPoint,
        EBST ebst)
    {
        if (hotPoint.TemperatureIn - coldPoint.TemperatureIn < data.Ebst.MinDeltaT)
            EBST1(data, ebst, hotPoint, coldPoint);
        else
        {
            double heatLoadRecuperator = Math.Min(hotPoint.HeatLoad, coldPoint.HeatLoad);
            double subColdT = GetSubTemperature(coldPoint, heatLoadRecuperator, true);
            double subHotT = GetSubTemperature(hotPoint, heatLoadRecuperator, false);

            double deltaT1 = subHotT - coldPoint.TemperatureIn;
            double deltaT2 = hotPoint.TemperatureIn - subColdT;
            if (deltaT1 < data.Ebst.MinDeltaT || deltaT2 < data.Ebst.MinDeltaT)
                EBST2(data, deltaT2, deltaT1, coldPoint, hotPoint, ebst);
            else if (hotPoint.HeatLoad + TOLERANCE_DECOMPOSITION < coldPoint.HeatLoad)
                EBST3(data, hotPoint, coldPoint, ebst);
            else if (hotPoint.HeatLoad > coldPoint.HeatLoad + TOLERANCE_DECOMPOSITION)
                EBST4(data, coldPoint, hotPoint, ebst);
            else
                EBST5(coldPoint, ebst, hotPoint);
        }
    }
    private static double CalculateOptimalHeatTransferHEN(DataMilp data, Point p)
    {
        StageInDivision hotPoint = data.HotStreams[p.HotStream].Divisions[p.HotDivision].Stages[p.HotStage];
        StageInDivision coldPoint = data.ColdStreams[p.ColdStream].Divisions[p.ColdDivision].Stages[p.ColdStage];
        double heatLoadRecuperator = Math.Min(hotPoint.HeatLoad, coldPoint.HeatLoad);
        double subColdT = GetSubTemperature(coldPoint, heatLoadRecuperator, true);
        double subHotT = GetSubTemperature(hotPoint, heatLoadRecuperator, false);

        double deltaT1 = subHotT - coldPoint.TemperatureIn;
        double deltaT2 = hotPoint.TemperatureIn - subColdT;
        if (deltaT2 > deltaT1)
        {
            subHotT = data.Ebst.MinDeltaT + coldPoint.TemperatureIn;
            heatLoadRecuperator = hotPoint.HeatCapacity * (hotPoint.TemperatureIn - subHotT);
            /*subColdT = GetSubTemperature(coldPoint, heatLoadRecuperator, true);*/
        }
        else
        {
            subColdT = hotPoint.TemperatureIn - data.Ebst.MinDeltaT;
            heatLoadRecuperator = coldPoint.HeatCapacity * (subColdT - coldPoint.TemperatureIn);
            /*subHotT = GetSubTemperature(hotPoint, heatLoadRecuperator, false);*/
        }

        EBST ebst = new(data.Ebst);
        HenOptimizationData dataOptimization = new(ebst, data, hotPoint, coldPoint);
        HenOptimization henOptimization = new(dataOptimization);
        HenOptimization.OptimResult result = henOptimization.HEN_optim_EBST(heatLoadRecuperator);
        return result.SumEbst;
    }
    private static EBST CalculateOptimalHeatTransferEbst(DataMilp data, Point p)
    {
        StageInDivision hotPoint = data.HotStreams[p.HotStream].Divisions[p.HotDivision].Stages[p.HotStage];
        StageInDivision coldPoint = data.ColdStreams[p.ColdStream].Divisions[p.ColdDivision].Stages[p.ColdStage];
        double heatLoadRecuperator = Math.Min(hotPoint.HeatLoad, coldPoint.HeatLoad);
        double subColdT = GetSubTemperature(coldPoint, heatLoadRecuperator, true);
        double subHotT = GetSubTemperature(hotPoint, heatLoadRecuperator, false);

        double deltaT1 = subHotT - coldPoint.TemperatureIn;
        double deltaT2 = hotPoint.TemperatureIn - subColdT;
        if (deltaT2 > deltaT1)
        {
            subHotT = data.Ebst.MinDeltaT + coldPoint.TemperatureIn;
            heatLoadRecuperator = hotPoint.HeatCapacity * (hotPoint.TemperatureIn - subHotT);
            /*subColdT = GetSubTemperature(coldPoint, heatLoadRecuperator, true);*/
        }
        else
        {
            subColdT = hotPoint.TemperatureIn - data.Ebst.MinDeltaT;
            heatLoadRecuperator = coldPoint.HeatCapacity * (subColdT - coldPoint.TemperatureIn);
            /*subHotT = GetSubTemperature(hotPoint, heatLoadRecuperator, false);*/
        }

        EBST ebst = new(data.Ebst);
        HenOptimizationData dataOptimization = new(ebst, data, hotPoint, coldPoint);
        HenOptimization henOptimization = new(dataOptimization);
        HenOptimization.OptimResult result = henOptimization.HEN_optim_EBST(heatLoadRecuperator);
        return ebst;
    }
    /// <summary>
    /// НАХОЖДЕНИЕ ОПТИМАЛЬНЫХ ОЦЕНОК НА ТЕПЛООБМЕН ПАРЫ ПОТОКОВ
    /// </summary>
    /// <param name="data">Входящие данные</param>
    /// <param name="p">Точка, потенциально, для рекуператора</param>
    /// <returns></returns>
    private static EBST CalculateOptimalHeatTransfer(DataMilp data, Point p)
    {
        StageInDivision hotPoint = data.HotStreams[p.HotStream].Divisions[p.HotDivision].Stages[p.HotStage];
        StageInDivision coldPoint = data.ColdStreams[p.ColdStream].Divisions[p.ColdDivision].Stages[p.ColdStage];
        EBST ebst = new(data.Ebst);

        CalculateOptimalHeatTransfer(data, hotPoint, coldPoint, ebst);
        return ebst;
    }
    /// <summary>
    /// НАХОЖДЕНИЕ ОПТИМАЛЬНЫХ ОЦЕНОК НА ТЕПЛООБМЕН ПАРЫ ПОТОКОВ
    /// </summary>
    /// <param name="data">Входящие данные</param>
    /// <param name="p">Точка, потенциально, для рекуператора</param>
    /// <returns></returns>
    private static double CalculateOptimalHeatTransferNN(DataMilp data, Point p, NeuralNetModel model, DataScaler inScaler, DataScaler outScaler)
    {
        StageInDivision hotPoint = data.HotStreams[p.HotStream].Divisions[p.HotDivision].Stages[p.HotStage];
        StageInDivision coldPoint = data.ColdStreams[p.ColdStream].Divisions[p.ColdDivision].Stages[p.ColdStage];
        var cooler = data.ColdExternalUtilities[ID_COOLER];
        var heater = data.HotExternalUtilities[ID_HEATER];

        double[] input =
        [
            hotPoint.WaterEquivalent, coldPoint.WaterEquivalent,
            cooler.HeatTransferCoefficient, heater.HeatTransferCoefficient,
            data.Ebst.CGamma, data.Ebst.CostCoeff,
            cooler.Cost, heater.Cost,
            coldPoint.TemperatureIn, hotPoint.TemperatureIn,
            hotPoint.TemperatureOut, hotPoint.HeatLoad, coldPoint.HeatLoad, coldPoint.TemperatureOut,
            hotPoint.HeatCapacity, coldPoint.HeatCapacity/*, data.Ebst.MinDeltaT*/
        ];

        // 1. Физическая проверка: обучалась ли сеть на таких температурных соотношениях
        double minDeltaT = data.Ebst.MinDeltaT;
        bool canRecuperate = hotPoint.TemperatureIn >= coldPoint.TemperatureIn + minDeltaT
                             && hotPoint.TemperatureIn > hotPoint.TemperatureOut
                             && coldPoint.TemperatureOut > coldPoint.TemperatureIn;

        if (!canRecuperate || !inScaler.IsInBounds(input))
        {
            if (!canRecuperate) Message.Normal("cant Recuperate");
            return CalculateOptimalHeatTransferHEN(data, p);
        }

        double[] output = Program.Run(input, model, inScaler, outScaler);
        return output[1];
    }
}