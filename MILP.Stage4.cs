using System;
using HenSQP;
using static ConfigEBST;

internal static partial class MILP
{
    private static (double, double) FindCost(DataMILP data, EBST[,] ebsts, double summCostOld)
    {
        int hotCount = data.GetHotLength();
        int coldCount = data.GetColdLength();

        // ЭТАП 1: Расчет оценок ЭБСТ
        ebsts = CalculateEBST(data, ebsts);
        EBST[,] squareEbsts = BuildSquareMatrix(data, ebsts);
        (_, double[,] costs) = GetSummCost(squareEbsts);

        // ЭТАП 2: Решение задачи о назначениях (MILP)
        (bool[,] assignment, double milpCost) = MunkresSolver.Solve(costs);

        // ЭТАП 3: Решение задачи NLP (аналог HEN_optim из INPUT.m)
        // TODO: Вызвать метод глобальной NLP-оптимизации из HenOptimization,
        // который вернет массив X (сначала Qh[0..hotCount-1], затем Qc[0..coldCount-1]) и стоимость summCost (SUM_F).
        double[] X = Array.Empty<double>(); // /* henOptimization.HEN_optim(data, ebsts, assignment) */
        double summCost = milpCost;         // /* результат SUM_F из HEN_optim */

        // ЭТАП 4: Нахождение новых приближений по закрепляемым переменным (Beta и Alpha)
        UpdateApproximations(data, X, hotCount, coldCount);

        // Аналог System_param: пересчет температур, теплоемкостей и тепловых нагрузок потоков
        RecalculateAllStreams(data);

        double deltaCost = Math.Abs(summCostOld - summCost);
        return (deltaCost, summCost);
    }

    /// <summary>
    /// ЭТАП 4: Обновление коэффициентов распределения по стадиям (Beta) и ветвям (Alpha)
    /// </summary>
    private static void UpdateApproximations(DataMILP data, double[] X, int hotCount, int coldCount)
    {
        // В INPUT.m используется TOL_L2 = 0.0000001, что соответствует TOLERANCE_AGGREGATION_PROCEDURE
        const double tolL2 = TOLERANCE_AGGREGATION_PROCEDURE;

        double[] qh = new double[hotCount];
        double[] qc = new double[coldCount];
        Array.Copy(X, 0, qh, 0, hotCount);
        Array.Copy(X, hotCount, qc, 0, coldCount);

        // 1. Обновление коэффициентов для ХОЛОДНЫХ потоков (Beta_j и Alfaj)
        for (int cs = 0; cs < data.ColdStreams.Length; cs++)
        {
            FullEnergyStream stream = data.ColdStreams[cs];
            int nStages = stream.Stages.Length;
            int nDivisions = stream.Divisions.Length;
            double qcSumTotal = stream.Heat;

            double[] sumQc = new double[nStages];
            double errC = 1.0;

            for (int q = 0; q < nStages; q++)
            {
                sumQc[q] = 0.0;
                for (int l = 0; l < nDivisions; l++)
                {
                    GetIdPoints(data, new Point(0, 0, 0, cs, q, l), out _, out int idCold);
                    sumQc[q] += qc[idCold];
                }

                double beta = qcSumTotal != 0 ? sumQc[q] / qcSumTotal : 0.0;
                if (beta < tolL2)
                {
                    beta = 0.0;
                    sumQc[q] = 0.0;
                }

                stream.Stages[q].Beta = beta;
                errC -= beta;
            }

            // Балансировка погрешности errC по стадиям
            if (errC != 0.0)
            {
                for (int q = nStages - 1; q >= 0; q--)
                {
                    if (stream.Stages[q].Beta > 0.0)
                    {
                        if (stream.Stages[q].Beta < errC)
                        {
                            stream.Stages[q].Beta += errC;
                            sumQc[q] = stream.Stages[q].Beta * qcSumTotal;
                            break;
                        }
                        else if (stream.Stages[q].Beta > errC)
                        {
                            stream.Stages[q].Beta += errC;
                            sumQc[q] = stream.Stages[q].Beta * qcSumTotal;
                            if (stream.Stages[q].Beta < 0.0)
                            {
                                errC = stream.Stages[q].Beta;
                                stream.Stages[q].Beta = 0.0;
                                sumQc[q] = 0.0;
                            }
                            else
                            {
                                break;
                            }
                        }
                    }
                }
            }

            // Расчет и балансировка Alpha по делениям (ветвям) внутри каждой стадии
            for (int q = 0; q < nStages; q++)
            {
                double errLc = 1.0;
                for (int l = 0; l < nDivisions; l++)
                {
                    GetIdPoints(data, new Point(0, 0, 0, cs, q, l), out _, out int idCold);
                    StageInDivision point = stream.Divisions[l].Stages[q];

                    double alpha = sumQc[q] == 0.0
                        ? 1.0 / nDivisions
                        : qc[idCold] / sumQc[q];

                    if (alpha < tolL2)
                    {
                        alpha = 0.0;
                    }

                    point.Alpha = alpha;
                    errLc -= alpha;
                }

                if (errLc != 0.0)
                {
                    for (int l = nDivisions - 1; l >= 0; l--)
                    {
                        StageInDivision point = stream.Divisions[l].Stages[q];
                        if (point.Alpha > 0.0)
                        {
                            if (point.Alpha < errLc)
                            {
                                point.Alpha += errLc;
                                break;
                            }
                            else if (point.Alpha > errLc)
                            {
                                point.Alpha += errLc;
                                if (point.Alpha < 0.0)
                                {
                                    errLc = point.Alpha;
                                    point.Alpha = 0.0;
                                }
                                else
                                {
                                    break;
                                }
                            }
                        }
                    }
                }
            }
        }

        // 2. Обновление коэффициентов для ГОРЯЧИХ потоков (Beta_i и Alfai)
        for (int hs = 0; hs < data.HotStreams.Length; hs++)
        {
            FullEnergyStream stream = data.HotStreams[hs];
            int nStages = stream.Stages.Length;
            int nDivisions = stream.Divisions.Length;
            double qhSumTotal = stream.Heat;

            double[] sumQh = new double[nStages];
            double errH = 1.0;

            for (int q = 0; q < nStages; q++)
            {
                sumQh[q] = 0.0;
                for (int l = 0; l < nDivisions; l++)
                {
                    GetIdPoints(data, new Point(hs, q, l, 0, 0, 0), out int idHot, out _);
                    sumQh[q] += qh[idHot];
                }

                double beta = qhSumTotal != 0 ? sumQh[q] / qhSumTotal : 0.0;
                if (beta < tolL2)
                {
                    beta = 0.0;
                    sumQh[q] = 0.0;
                }

                stream.Stages[q].Beta = beta;
                errH -= beta;
            }

            // Балансировка погрешности errH по стадиям
            if (errH != 0.0)
            {
                for (int q = nStages - 1; q >= 0; q--)
                {
                    if (stream.Stages[q].Beta > 0.0)
                    {
                        if (stream.Stages[q].Beta < errH)
                        {
                            stream.Stages[q].Beta += errH;
                            sumQh[q] = stream.Stages[q].Beta * qhSumTotal;
                            break;
                        }
                        else if (stream.Stages[q].Beta > errH)
                        {
                            stream.Stages[q].Beta += errH;
                            sumQh[q] = stream.Stages[q].Beta * qhSumTotal;
                            if (stream.Stages[q].Beta < 0.0)
                            {
                                errH = stream.Stages[q].Beta;
                                stream.Stages[q].Beta = 0.0;
                                sumQh[q] = 0.0;
                            }
                            else
                            {
                                break;
                            }
                        }
                    }
                }
            }

            // Расчет и балансировка Alpha по делениям (ветвям) внутри каждой стадии
            for (int q = 0; q < nStages; q++)
            {
                double errLh = 1.0;
                for (int l = 0; l < nDivisions; l++)
                {
                    GetIdPoints(data, new Point(hs, q, l, 0, 0, 0), out int idHot, out _);
                    StageInDivision point = stream.Divisions[l].Stages[q];

                    double alpha = sumQh[q] == 0.0
                        ? 1.0 / nDivisions
                        : qh[idHot] / sumQh[q];

                    if (alpha < tolL2)
                    {
                        alpha = 0.0;
                    }

                    point.Alpha = alpha;
                    errLh -= alpha;
                }

                if (errLh != 0.0)
                {
                    for (int l = nDivisions - 1; l >= 0; l--)
                    {
                        StageInDivision point = stream.Divisions[l].Stages[q];
                        if (point.Alpha > 0.0)
                        {
                            if (point.Alpha < errLh)
                            {
                                point.Alpha += errLh;
                                break;
                            }
                            else if (point.Alpha > errLh)
                            {
                                point.Alpha += errLh;
                                if (point.Alpha < 0.0)
                                {
                                    errLh = point.Alpha;
                                    point.Alpha = 0.0;
                                }
                                else
                                {
                                    break;
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Аналог System_param: пересчет температур стадий и параметров StageInDivision
    /// после обновления коэффициентов Beta и Alpha
    /// </summary>
    private static void RecalculateAllStreams(DataMILP data)
    {
        foreach (FullEnergyStream stream in data.HotStreams)
            RecalculateStream(stream);

        foreach (FullEnergyStream stream in data.ColdStreams)
            RecalculateStream(stream);
    }

    private static void RecalculateStream(FullEnergyStream stream)
    {
        bool isHot = stream.TemperatureIn > stream.TemperatureOut;
        double totalHeat = stream.Heat;

        // 1. Пересчет температур на каждой стадии по обновленным Beta
        for (int q = 0; q < stream.Stages.Length; q++)
        {
            Stage stage = stream.Stages[q];
            double tin = q == 0 ? stream.TemperatureIn : stream.Stages[q - 1].TemperatureOut;
            double shiftT = stream.HeatCapacity != 0 ? (totalHeat * stage.Beta / stream.HeatCapacity) : 0.0;
            if (isHot) shiftT = -shiftT;

            stage.TemperatureIn = tin;
            stage.TemperatureOut = tin + shiftT;
        }

        // 2. Пересчет параметров в каждом делении по обновленным Alpha и стадиям
        for (int l = 0; l < stream.Divisions.Length; l++)
        {
            for (int q = 0; q < stream.Stages.Length; q++)
            {
                Stage stage = stream.Stages[q];
                StageInDivision point = stream.Divisions[l].Stages[q];

                point.HeatLoad = totalHeat * stage.Beta * point.Alpha;
                point.HeatCapacity = stream.HeatCapacity * point.Alpha;
                point.TemperatureIn = stage.TemperatureIn;

                if (point.HeatCapacity == 0.0)
                {
                    point.TemperatureOut = point.TemperatureIn;
                }
                else
                {
                    double shiftT = point.HeatLoad / point.HeatCapacity;
                    if (isHot) shiftT = -shiftT;
                    point.TemperatureOut = point.TemperatureIn + shiftT;
                }
            }
        }
    }
}
