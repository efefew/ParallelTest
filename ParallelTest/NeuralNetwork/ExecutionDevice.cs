namespace NeuralNetwork
{
    /// <summary>
    /// Режим аппаратного ускорения вычислений нейросети.
    /// </summary>
    public enum ExecutionDevice
    {
        /// <summary>
        /// Последовательное выполнение в одном потоке CPU (без накладных расходов на синхронизацию).
        /// </summary>
        None = 0,

        /// <summary>
        /// Многопоточное выполнение на ядрах центрального процессора (Parallel.For).
        /// </summary>
        Cpu = 1,

        /// <summary>
        /// Выполнение матричных операций на видеокарте (ILGPU: CUDA / OpenCL / CPU-акселератор).
        /// </summary>
        Gpu = 2,

        /// <summary>
        /// Гибридный режим: часть батча обрабатывается на GPU, часть параллельно на ядрах CPU.
        /// </summary>
        CpuAndGpu = 3
    }
}
