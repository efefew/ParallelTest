// ReSharper disable InconsistentNaming

using Accord.Math;
using HenSQP;
using static ConfigEBST;

internal static partial class MILP
{   
    public const int ID_COOLER = 0;
    public const int ID_HEATER = 0;

    /// <summary>
    /// Построение матрицы квадратного вида (дополнение фиктивными потоками с внешними утилитами)
    /// </summary>
    /// <param name="data">Входящие данные</param>
    /// <param name="ebsts">Исходная матрица ЭБСТ</param>
    /// <returns>Квадратная матрица ЭБСТ</returns>
    private static EBST[,] BuildSquareMatrix(DataMILP data, EBST[,] ebsts)
    {
        int hotCount = ebsts.GetLength(0);
        int coldCount = ebsts.GetLength(1);

        if (hotCount == coldCount)
            return ebsts;

        int maxSize = Math.Max(hotCount, coldCount);
        EBST[,] squareMatrix = new EBST[maxSize, maxSize];

        // Копируем уже рассчитанные блоки
        for (int i = 0; i < hotCount; i++)
        {
            for (int j = 0; j < coldCount; j++)
            {
                squareMatrix[i, j] = ebsts[i, j];
            }
        }

        // Случай 1: горячих точек меньше, чем холодных (v = 6 — только нагреватели)
        if (hotCount < coldCount)
        {
            // Собираем плоский список холодных точек в том же порядке индексов, что и в GetIdPoints
            StageInDivision[] coldPoints = GetAllColdPoints(data, coldCount);

            for (int j = 0; j < coldCount; j++)
            {
                // Рассчитываем эталонный блок с нагревателем для j-го холодного потока
                EBST templateHeater = new(data.Ebst);
                templateHeater.CalculateHeater(data.HotExternalUtilities[ID_HEATER], coldPoints[j]);

                for (int i = hotCount; i < coldCount; i++)
                {
                    squareMatrix[i, j] = templateHeater;
                }
            }
        }
        // Случай 2: горячих точек больше, чем холодных (v = 7 — только холодильники)
        else
        {
            // Собираем плоский список горячих точек в том же порядке индексов, что и в GetIdPoints
            StageInDivision[] hotPoints = GetAllHotPoints(data, hotCount);

            for (int i = 0; i < hotCount; i++)
            {
                // Рассчитываем эталонный блок с холодильником для i-го горячего потока
                EBST templateCooler = new(data.Ebst);
                templateCooler.CalculateCooler(data.ColdExternalUtilities[ID_COOLER], hotPoints[i]);

                for (int j = coldCount; j < hotCount; j++)
                {
                    squareMatrix[i, j] = templateCooler;
                }
            }
        }

        return squareMatrix;
    }

    private static StageInDivision[] GetAllHotPoints(DataMILP data, int hotCount)
    {
        StageInDivision[] points = new StageInDivision[hotCount];
        for (int s = 0; s < data.HotStreams.Length; s++)
            for (int d = 0; d < data.HotStreams[s].Divisions.Length; d++)
                for (int st = 0; st < data.HotStreams[s].Stages.Length; st++)
                {
                    Point p = new(s, st, d, 0, 0, 0);
                    GetIdPoints(data, p, out int idHot, out _);
                    points[idHot] = data.HotStreams[s].Divisions[d].Stages[st];
                }
        return points;
    }

    private static StageInDivision[] GetAllColdPoints(DataMILP data, int coldCount)
    {
        StageInDivision[] points = new StageInDivision[coldCount];
        for (int s = 0; s < data.ColdStreams.Length; s++)
            for (int d = 0; d < data.ColdStreams[s].Divisions.Length; d++)
                for (int st = 0; st < data.ColdStreams[s].Stages.Length; st++)
                {
                    Point p = new(0, 0, 0, s, st, d);
                    GetIdPoints(data, p, out _, out int idCold);
                    points[idCold] = data.ColdStreams[s].Divisions[d].Stages[st];
                }
        return points;
    }

    private static (double, double) FindMinCost(DataMILP data, EBST[,] ebsts, double E = 1, int iterations = 25)
    {
        int id = 1;
        (double deltaCost, double summCost) = FindCost(data, ebsts, 0);
        while(id < iterations && deltaCost >= E)
        {
            (deltaCost, summCost) = FindCost(data, ebsts, summCost);
            id++;
            Console.WriteLine($"deltaCost: {deltaCost}, summCost {summCost}");
        }
        return (deltaCost, summCost);
    }
    private static (double, double) FindCost(DataMILP data, EBST[,] ebsts, double summCostOld)
    {
        double deltaCost = 0;
        double summCost = 0;

        ebsts = CalculateEBST(data, ebsts);
        ebsts = BuildSquareMatrix(data, ebsts);
        (summCost, double[,] costs) = GetSummCost(ebsts);
        (bool[,] assignment, double milpCost) = MunkresSolver.Solve(costs);
        //TODO ЭТАП 4 НАХОЖДЕНИЕ НОВЫХ ПРИБЛИЖЕНИЙ ПО ЗАКРЕПЛЯЕМЫМ ПЕРЕМЕННЫМ

        deltaCost = Math.Abs(summCostOld - summCost);
        return (deltaCost, summCost);
    }

    private static (double, double[,]) GetSummCost(EBST[,] ebsts)
    {
        double[,] costs = new double[ebsts.GetLength(0), ebsts.GetLength(1)];
        double summCost = 0;
        for(int x = 0; x < costs.GetLength(0); x++)
        {
            for (int y = 0; y < costs.GetLength(0); y++)
            {
                costs[x, y] = ebsts[x,y].GetSummCost();
                summCost += costs[x, y];
            }
        }
        return (summCost, costs);
    }
    private static void EBST5(StageInDivision coldPoint, EBST ebst, StageInDivision hotPoint)
    {
        ebst.CalculateRecuperator(coldPoint.TemperatureOut, hotPoint.TemperatureOut, coldPoint, hotPoint, coldPoint.HeatLoad);
    }

    private static void EBST4(DataMILP data, StageInDivision coldPoint, StageInDivision hotPoint, EBST ebst)
    {
        double heatLoadRecuperator = coldPoint.HeatLoad;
        double subHotT = GetSubTemperature(hotPoint, heatLoadRecuperator, false);
        ebst.CalculateRecuperator(coldPoint.TemperatureOut, subHotT, coldPoint, hotPoint, heatLoadRecuperator);
        ebst.CalculateCooler(data.ColdExternalUtilities[ID_COOLER], hotPoint, hotTin : subHotT, heatLoadRecuperator: heatLoadRecuperator);
    }

    private static void EBST3(DataMILP data, StageInDivision hotPoint, StageInDivision coldPoint, EBST ebst)
    {
        double heatLoadRecuperator = hotPoint.HeatLoad;
        double subColdT = GetSubTemperature(coldPoint, heatLoadRecuperator, true);
        ebst.CalculateRecuperator(subColdT, hotPoint.TemperatureOut, coldPoint, hotPoint, heatLoadRecuperator);
        ebst.CalculateHeater(data.HotExternalUtilities[ID_HEATER], coldPoint, coldTin : subColdT, heatLoadRecuperator: heatLoadRecuperator);
    }

    private static void EBST2(DataMILP data, double deltaT2, double deltaT1, StageInDivision coldPoint,
        StageInDivision hotPoint, EBST ebst)
    {
        double subHotT, subColdT, heatLoadRecuperator;
        if(deltaT2 > deltaT1)
        {
            subHotT = data.Ebst.MinDeltaT + coldPoint.TemperatureIn;
            heatLoadRecuperator = hotPoint.HeatCapacity * (hotPoint.TemperatureIn - subHotT);
            subColdT = GetSubTemperature(coldPoint, heatLoadRecuperator, true);
        }
        else
        {
            subColdT = hotPoint.TemperatureIn - data.Ebst.MinDeltaT;
            heatLoadRecuperator = coldPoint.HeatCapacity * (subColdT - coldPoint.TemperatureIn);
            subHotT = GetSubTemperature(hotPoint, heatLoadRecuperator, false);
        }
        
        ebst.CalculateRecuperator(subColdT, subHotT, coldPoint, hotPoint, heatLoadRecuperator);
        ebst.CalculateCooler(data.ColdExternalUtilities[ID_COOLER], hotPoint, hotTin : subHotT, heatLoadRecuperator: heatLoadRecuperator);
        ebst.CalculateHeater(data.HotExternalUtilities[ID_HEATER], coldPoint, coldTin : subColdT, heatLoadRecuperator: heatLoadRecuperator);
    }

    private static void EBST1(DataMILP data, EBST ebst, StageInDivision hotPoint, StageInDivision coldPoint)
    {
        ebst.CalculateCooler(data.ColdExternalUtilities[ID_COOLER], hotPoint);
        ebst.CalculateHeater(data.HotExternalUtilities[ID_HEATER], coldPoint);
    }

    /// <summary>
    /// Нахождение температуры промежуточного потока
    /// </summary>
    /// <param name="point"></param>
    /// <param name="heatLoadRecuperator"></param>
    /// <param name="positive"></param>
    /// <returns></returns>
    public static double GetSubTemperature(StageInDivision point, double heatLoadRecuperator, bool positive)
    {
        return point.HeatCapacity != 0
            ? point.TemperatureIn + (heatLoadRecuperator / point.HeatCapacity) * (positive ? 1.0 : -1.0)
            : point.TemperatureIn;
    }

    private static void GetIdPoints(DataMILP data, Point p, out int idHot, out int idCold)
    {
        int countHotDivisions = data.HotStreams[p.HotStream].Divisions.Length; // Количество делений (горячие)
        int countHotStages = data.HotStreams[p.HotStream].Stages.Length; // Количество ступеней (горячие)

        int countColdDivisions = data.ColdStreams[p.ColdStream].Divisions.Length; // Количество делений (холодные)
        int countColdStages = data.ColdStreams[p.ColdStream].Stages.Length; // Количество ступеней (холодные)

        idHot = (p.HotStream * countHotDivisions * countHotStages) + (p.HotDivision * countHotStages) + p.HotStage;
        idCold = (p.ColdStream * countColdDivisions * countColdStages) + (p.ColdDivision * countColdStages) + p.ColdStage;
    }
}