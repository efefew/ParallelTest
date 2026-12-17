using System;
using System.Collections.Generic;

public class MunkresSolver
{
    public static (bool[,] assignment, double cost) Solve(double[,] costMat)
    {
        int origRows = costMat.GetLength(0);
        int origCols = costMat.GetLength(1);

        bool[,] assignment = new bool[origRows, origCols];
        double cost = 0.0;

        // Копируем матрицу, заменяя NaN на PositiveInfinity
        double[,] cleanMat = new double[origRows, origCols];
        bool[] validRow = new bool[origRows];
        bool[] validCol = new bool[origCols];

        for (int r = 0; r < origRows; r++)
        {
            for (int c = 0; c < origCols; c++)
            {
                double val = costMat[r, c];
                if (double.IsNaN(val))
                    val = double.PositiveInfinity;

                cleanMat[r, c] = val;

                if (!double.IsPositiveInfinity(val))
                {
                    validRow[r] = true;
                    validCol[c] = true;
                }
            }
        }

        // Собираем индексы валидных строк и столбцов
        List<int> rIndices = new List<int>();
        for (int r = 0; r < origRows; r++)
            if (validRow[r]) rIndices.Add(r);

        List<int> cIndices = new List<int>();
        for (int c = 0; c < origCols; c++)
            if (validCol[c]) cIndices.Add(c);

        int nRows = rIndices.Count;
        int nCols = cIndices.Count;
        int n = Math.Max(nRows, nCols);

        if (n == 0)
            return (assignment, cost);

        // Формируем квадратную рабочую матрицу dMat (остаток заполняется нулями)
        double[,] dMat = new double[n, n];
        for (int i = 0; i < nRows; i++)
        {
            for (int j = 0; j < nCols; j++)
            {
                dMat[i, j] = cleanMat[rIndices[i], cIndices[j]];
            }
        }

        //*************************************************
        // Алгоритм Манкреса начинается здесь
        //*************************************************

        // ШАГ 1: Вычитаем минимальный элемент каждой строки из всех элементов этой строки
        for (int r = 0; r < n; r++)
        {
            double minVal = double.PositiveInfinity;
            for (int c = 0; c < n; c++)
            {
                if (dMat[r, c] < minVal)
                    minVal = dMat[r, c];
            }
            for (int c = 0; c < n; c++)
            {
                dMat[r, c] -= minVal;
            }
        }

        // ШАГ 2: Находим нули и отмечаем их звёздочкой (starZ), если в строке и столбце ещё нет звёздочек
        bool[,] starZ = new bool[n, n];
        bool[] rowHasStar = new bool[n];
        bool[] colHasStar = new bool[n];

        for (int r = 0; r < n; r++)
        {
            for (int c = 0; c < n; c++)
            {
                if (dMat[r, c] == 0.0 && !rowHasStar[r] && !colHasStar[c])
                {
                    starZ[r, c] = true;
                    rowHasStar[r] = true;
                    colHasStar[c] = true;
                }
            }
        }

        bool[,] primeZ = new bool[n, n];
        bool[] coverColumn = new bool[n];
        bool[] coverRow = new bool[n];

        while (true)
        {
            // ШАГ 3: Покрываем каждый столбец, содержащий нуль со звёздочкой
            Array.Clear(primeZ, 0, primeZ.Length);
            Array.Clear(coverColumn, 0, n);
            int coveredColsCount = 0;

            for (int c = 0; c < n; c++)
            {
                for (int r = 0; r < n; r++)
                {
                    if (starZ[r, c])
                    {
                        coverColumn[c] = true;
                        coveredColsCount++;
                        break;
                    }
                }
            }

            if (coveredColsCount == n)
                break;

            Array.Clear(coverRow, 0, n);
            int uZr = -1, uZc = -1;

            while (true)
            {
                // ШАГ 4: Ищем непокрытый нуль и помечаем его штрихом (primeZ)
                int step = 6;
                while (FindUncoveredZero(dMat, coverRow, coverColumn, n, out uZr, out uZc))
                {
                    primeZ[uZr, uZc] = true;

                    // Ищем нуль со звёздочкой в той же строке
                    int starCol = -1;
                    for (int c = 0; c < n; c++)
                    {
                        if (starZ[uZr, c])
                        {
                            starCol = c;
                            break;
                        }
                    }

                    if (starCol == -1)
                    {
                        step = 5;
                        break;
                    }

                    coverRow[uZr] = true;
                    coverColumn[starCol] = false;
                }

                if (step == 6)
                {
                    // ШАГ 6: Находим минимальный непокрытый элемент
                    double minVal = double.PositiveInfinity;
                    for (int r = 0; r < n; r++)
                    {
                        if (coverRow[r]) continue;
                        for (int c = 0; c < n; c++)
                        {
                            if (!coverColumn[c] && dMat[r, c] < minVal)
                                minVal = dMat[r, c];
                        }
                    }

                    if (double.IsPositiveInfinity(minVal))
                        return (assignment, cost);

                    // Добавляем minVal к дважды покрытым элементам и вычитаем из непокрытых
                    for (int r = 0; r < n; r++)
                    {
                        for (int c = 0; c < n; c++)
                        {
                            if (coverRow[r] && coverColumn[c])
                                dMat[r, c] += minVal;
                            else if (!coverRow[r] && !coverColumn[c])
                                dMat[r, c] -= minVal;
                        }
                    }
                }
                else
                {
                    break;
                }
            }

            // ШАГ 5: Строим чередующуюся цепочку из нулей со штрихами и звёздочками
            int rowZ1 = FindStarInCol(starZ, uZc, n);
            starZ[uZr, uZc] = true;

            while (rowZ1 != -1)
            {
                starZ[rowZ1, uZc] = false;
                uZc = FindPrimeInRow(primeZ, rowZ1, n);
                uZr = rowZ1;
                rowZ1 = FindStarInCol(starZ, uZc, n);
                starZ[uZr, uZc] = true;
            }
        }

        // Формируем итоговую матрицу назначений и подсчитываем стоимость
        for (int i = 0; i < nRows; i++)
        {
            for (int j = 0; j < nCols; j++)
            {
                if (starZ[i, j])
                {
                    int origR = rIndices[i];
                    int origC = cIndices[j];
                    assignment[origR, origC] = true;
                    cost += cleanMat[origR, origC];
                }
            }
        }

        return (assignment, cost);
    }

    private static bool FindUncoveredZero(double[,] dMat, bool[] coverRow, bool[] coverColumn, int n, out int row, out int col)
    {
        // Поиск по столбцам (column-major), как в MATLAB find(zP, 1)
        for (int c = 0; c < n; c++)
        {
            if (coverColumn[c]) continue;
            for (int r = 0; r < n; r++)
            {
                if (!coverRow[r] && dMat[r, c] == 0.0)
                {
                    row = r;
                    col = c;
                    return true;
                }
            }
        }
        row = -1;
        col = -1;
        return false;
    }

    private static int FindStarInCol(bool[,] starZ, int col, int n)
    {
        for (int r = 0; r < n; r++)
        {
            if (starZ[r, col]) return r;
        }
        return -1;
    }

    private static int FindPrimeInRow(bool[,] primeZ, int row, int n)
    {
        for (int c = 0; c < n; c++)
        {
            if (primeZ[row, c]) return c;
        }
        return -1;
    }
}
