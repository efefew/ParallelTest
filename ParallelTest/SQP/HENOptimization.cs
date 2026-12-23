namespace HenSQP
{
    using Accord.Math.Optimization;

    public class HenOptimization(HenOptimizationData data)
    {
        // Класс для возврата результатов (аналог выходных аргументов MATLAB)
        public class OptimResult
        {
            public double[]? XEbst { get; set; }
            public double SumEbst { get; set; }
            /// <summary>
            /// Статус успеха
            /// <br></br>
            /// Имитация exitflag из MATLAB (1 = сошелся, 0 = превышен лимит, -1 = ошибка)
            /// </summary>
            public ExitflagType Exitflag { get; set; }
        }

        private readonly HenOptimizationData _data = data;

        /// <summary>
        /// Функция конфигурирования задачи оптимизации
        /// </summary>
        /// <param name="dQhe">Начальное приближение тепловой нагрузки рекуператора</param>
        /// <returns>Результат оптимизации</returns>
        public OptimResult HEN_optim_EBST(double dQhe)
        {
            // 1. Безопасная начальная точка (x0) строго внутри допустимых границ [1e-10, min(Qh, Qc)]
            //double maxPossibleQ = Math.Min(_data.HotPoint.HeatLoad, _data.ColdPoint.HeatLoad);
            //double safeStart = maxPossibleQ > 1e-5
            //    ? Math.Clamp(dQhe, 1e-5, maxPossibleQ * 0.5)
            //    : 1e-5;

            double[] x0 = [dQhe];

            // 2. Определение целевой функции через структуру Accord.NET
            int numberOfVariables = x0.Length;
            NonlinearObjectiveFunction objectiveFunction = new(numberOfVariables, HEN_criteriy_EBST);

            // 3. Задание ограничений-границ (LB и UB) с явным указанием типа ограничения
            List<NonlinearConstraint> constraints = new();

            for (int i = 0; i < numberOfVariables; i++)
            {
                int index = i; // Локальная переменная для замыкания

                // Нижняя граница: x[index] >= 1e-10
                constraints.Add(new NonlinearConstraint(
                    numberOfVariables,
                    function: x => x[index],
                    shouldBe: ConstraintType.GreaterThanOrEqualTo,
                    value: 1e-10));

                // Верхняя граница: x[index] <= 1000000000
                constraints.Add(new NonlinearConstraint(
                    numberOfVariables,
                    function: x => x[index],
                    shouldBe: ConstraintType.LesserThanOrEqualTo,
                    value: 1000000000.0));
            }

            // 4. Добавление нелинейных ограничений (все приведены к виду f(x) <= 0)
            HEN_constraints_EBST(constraints, numberOfVariables);

            // 5. Настройка и инициализация решателя COBYLA
            Cobyla cobyla = new(objectiveFunction, constraints.ToArray())
            {
                MaxIterations = 5000
            };

            // 6. Запуск оптимизации
            bool success = cobyla.Minimize(x0);

            // 7. Формирование результатов
            return new OptimResult
            {
                XEbst = cobyla.Solution,
                SumEbst = cobyla.Value,
                // Имитация exitflag из MATLAB (1 = сошелся, 0 = превышен лимит, -1 = ошибка)
                Exitflag = success
                    ? ExitflagType.Success
                    : (cobyla.Iterations >= cobyla.MaxIterations ? ExitflagType.OverLimit : ExitflagType.Error)
            };
        }

        /// <summary>
        /// Критерий оптимальности задачи оптимизации ЭБСТ
        /// </summary>
        /// <param name="x">Нагрузка рекуператора</param>
        /// <returns>Сумма затрат ЭБСТ</returns>
        private double HEN_criteriy_EBST(double[] x)
        {
            double heatLoadRecuperator = x[0];
            double subHotT = Milp.GetSubTemperature(_data.HotPoint, heatLoadRecuperator, false);
            double subColdT = Milp.GetSubTemperature(_data.ColdPoint, heatLoadRecuperator, true);

            _data.Ebst.CalculateCooler(_data.Milp.ColdExternalUtilities[Milp.ID_COOLER], _data.HotPoint, heatLoadRecuperator, hotTin: subHotT);
            _data.Ebst.CalculateHeater(_data.Milp.HotExternalUtilities[Milp.ID_HEATER], _data.ColdPoint, heatLoadRecuperator, coldTin: subColdT);
            _data.Ebst.CalculateRecuperator(subColdT, subHotT, _data.ColdPoint, _data.HotPoint, heatLoadRecuperator);

            return _data.Ebst.GetSummCost();
        }


        /// <summary>
        /// Ограничения задачи оптимизации ЭБСТ (все заданы в форме f(x) <= 0)
        /// </summary>
        /// <param name="constraints">Список ограничений</param>
        /// <param name="nVars">Количество переменных</param>
        private void HEN_constraints_EBST(List<NonlinearConstraint> constraints, int nVars)
        {
            // 1. Ограничение E1: Напор на горячем конце рекуператора: delTij - (Thin - tCoutm) <= 0
            constraints.Add(new NonlinearConstraint(
                nVars,
                function: x =>
                {
                    double subColdT = Milp.GetSubTemperature(_data.ColdPoint, x[0], true);
                    return _data.Milp.Ebst.MinDeltaT - (_data.HotPoint.TemperatureIn - subColdT);
                },
                shouldBe: ConstraintType.LesserThanOrEqualTo,
                value: 0.0));

            // 2. Ограничение E2: Напор на холодном конце рекуператора: delTij - (tHoutm - Tcin) <= 0
            constraints.Add(new NonlinearConstraint(
                nVars,
                function: x =>
                {
                    double subHotT = Milp.GetSubTemperature(_data.HotPoint, x[0], false);
                    return _data.Milp.Ebst.MinDeltaT - (subHotT - _data.ColdPoint.TemperatureIn);
                },
                shouldBe: ConstraintType.LesserThanOrEqualTo,
                value: 0.0));

            // 3. Ограничение R1: Напор на выходе из нагревателя: delTij - (Tout_h - subColdT) <= 0
            constraints.Add(new NonlinearConstraint(
                nVars,
                function: x =>
                {
                    double subColdT = Milp.GetSubTemperature(_data.ColdPoint, x[0], true);
                    return _data.Milp.Ebst.MinDeltaT - (_data.Milp.HotExternalUtilities[Milp.ID_HEATER].TemperatureOut - subColdT);
                },
                shouldBe: ConstraintType.LesserThanOrEqualTo,
                value: 0.0));

            // 4. Ограничение R2: Напор на входе в нагреватель: delTij - (Tin_h - Tcout) <= 0
            constraints.Add(new NonlinearConstraint(
                nVars,
                function: x => _data.Milp.Ebst.MinDeltaT - (_data.Milp.HotExternalUtilities[Milp.ID_HEATER].TemperatureIn - _data.ColdPoint.TemperatureOut),
                shouldBe: ConstraintType.LesserThanOrEqualTo,
                value: 0.0));

            // 5. Ограничение R3: Положительность тепловой нагрузки нагревателя: TOLERANCE - dQreb <= 0
            constraints.Add(new NonlinearConstraint(
                nVars,
                function: x =>
                {
                    double dQreb = _data.ColdPoint.HeatLoad - x[0];
                    return ConfigEbst.TOLERANCE_CONSTR - dQreb;
                },
                shouldBe: ConstraintType.LesserThanOrEqualTo,
                value: 0.0));

            // 6. Ограничение C1: Напор на входе в холодильник: delTij - (subHotT - Tout_c) <= 0
            constraints.Add(new NonlinearConstraint(
                nVars,
                function: x =>
                {
                    double subHotT = Milp.GetSubTemperature(_data.HotPoint, x[0], false);
                    return _data.Milp.Ebst.MinDeltaT - (subHotT - _data.Milp.ColdExternalUtilities[Milp.ID_COOLER].TemperatureOut);
                },
                shouldBe: ConstraintType.LesserThanOrEqualTo,
                value: 0.0));

            // 7. Ограничение C2: Напор на выходе из холодильника: delTij - (Thout - Tin_c) <= 0
            constraints.Add(new NonlinearConstraint(
                nVars,
                function: x => _data.Milp.Ebst.MinDeltaT - (_data.HotPoint.TemperatureOut - _data.Milp.ColdExternalUtilities[Milp.ID_COOLER].TemperatureIn),
                shouldBe: ConstraintType.LesserThanOrEqualTo,
                value: 0.0));

            // 8. Ограничение C3: Положительность тепловой нагрузки холодильника: TOLERANCE - dQcol <= 0
            constraints.Add(new NonlinearConstraint(
                nVars,
                function: x =>
                {
                    double dQcol = _data.HotPoint.HeatLoad - x[0];
                    return ConfigEbst.TOLERANCE_CONSTR - dQcol;
                },
                shouldBe: ConstraintType.LesserThanOrEqualTo,
                value: 0.0));
        }
    }
}
