using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace OopMonitoringLab
{
    // ==========================
    // 1. МОДЕЛЬ ЗАПРОСА И ОТВЕТА
    // ==========================

    public class Request
    {
        public string ServiceName { get; set; } = string.Empty;
        public int PayloadSize { get; set; }
        public int? DeadlineMs { get; set; }

        public Request(string serviceName, int payloadSize, int? deadlineMs = null)
        {
            ServiceName = serviceName;
            PayloadSize = payloadSize;
            DeadlineMs = deadlineMs;
        }
    }

    public class Response
    {
        public bool IsSuccess { get; set; }
        public int LatencyMs { get; set; }
        public string? ErrorCode { get; set; }
        public string? ErrorMessage { get; set; }

        public Response(bool isSuccess, int latencyMs, string? errorCode = null, string? errorMessage = null)
        {
            IsSuccess = isSuccess;
            LatencyMs = latencyMs;
            ErrorCode = errorCode;
            ErrorMessage = errorMessage;
        }
    }

    // ================================
    // 2. ИНТЕРФЕЙС СЕРВИСА
    // ================================

    public interface IService
    {
        string Name { get; }
        int BaseLatencyMs { get; }
        double FailureProbability { get; }

        Response Process(Request request);
    }

    // ================================
    // 3. БАЗОВЫЙ КЛАСС СЕРВИСА
    // ================================

    public abstract class ServiceBase : IService
    {
        public string Name { get; protected set; }
        public int BaseLatencyMs { get; protected set; }
        public double FailureProbability { get; protected set; }

        private readonly Random _random = new Random();
        private int _requestCounter = 0;

        protected ServiceBase(string name, int baseLatencyMs, double failureProbability)
        {
            Name = name;
            BaseLatencyMs = baseLatencyMs;
            FailureProbability = failureProbability;
        }

        public abstract Response Process(Request request);

        protected int GenerateLatency()
        {
            int deviation = (int)(BaseLatencyMs * 0.3);
            return BaseLatencyMs + _random.Next(-deviation, deviation + 1);
        }

        protected bool IsSuccessful()
        {
            return _random.NextDouble() >= FailureProbability;
        }

        protected virtual void Log(Request request, Response response)
        {
            _requestCounter++;
            string status = response.IsSuccess ? "✓ УСПЕХ" : "✗ ОШИБКА";
            string errorInfo = response.IsSuccess ? "" : $" Код: {response.ErrorCode}";
            Console.WriteLine($"[{Name} #{_requestCounter:000}] {status}: Задержка={response.LatencyMs,3}мс, Размер={request.PayloadSize,4}б{errorInfo}");
        }
    }

    public class FastService : ServiceBase
    {
        public FastService() : base("FastService", baseLatencyMs: 50, failureProbability: 0.05) { }

        public override Response Process(Request request)
        {
            int latency = GenerateLatency();
            bool isSuccess = IsSuccessful();

            var response = new Response(
                isSuccess,
                latency,
                !isSuccess ? "ERR_FAST" : null,
                !isSuccess ? "Ошибка FastService" : null
            );

            Log(request, response);

            Thread.Sleep(latency);

            return response;
        }
    }

    public class SlowService : ServiceBase
    {
        public SlowService() : base("SlowService", baseLatencyMs: 200, failureProbability: 0.15) { }

        public override Response Process(Request request)
        {
            int latency = GenerateLatency();
            bool isSuccess = IsSuccessful();

            var response = new Response(
                isSuccess,
                latency,
                !isSuccess ? "ERR_SLOW" : null,
                !isSuccess ? "Ошибка SlowService" : null
            );

            Log(request, response);


            Thread.Sleep(latency);

            return response;
        }
    }

    // ================================
    // 4. МЕТРИКИ И СБОР НАБЛЮДАЕМОСТИ
    // ================================

    public class ServiceMetrics
    {
        public string ServiceName { get; }

        public int TotalRequests { get; private set; }
        public int SuccessfulRequests { get; private set; }
        public int FailedRequests { get; private set; }

        public double AverageLatencyMs { get; private set; }
        public int MaxLatencyMs { get; private set; }

        private double _totalLatencySum;

        // История запросов для расчета нагрузки
        private readonly Queue<DateTime> _requestTimestamps = new Queue<DateTime>();
        private const int LOAD_WINDOW_SECONDS = 30; // Окно для расчета нагрузки - 30 секунд

        public ServiceMetrics(string serviceName)
        {
            ServiceName = serviceName;
            TotalRequests = 0;
            SuccessfulRequests = 0;
            FailedRequests = 0;
            AverageLatencyMs = 0;
            MaxLatencyMs = 0;
            _totalLatencySum = 0;
        }

        public double ErrorRate => TotalRequests == 0 ? 0 : (double)FailedRequests / TotalRequests * 100;

        public double CurrentLoadPerSecond
        {
            get
            {
                CleanOldTimestamps();
                if (_requestTimestamps.Count == 0) return 0;

                var windowSpan = DateTime.Now - _requestTimestamps.Peek();
                if (windowSpan.TotalSeconds == 0) return _requestTimestamps.Count;

                return _requestTimestamps.Count / windowSpan.TotalSeconds;
            }
        }

        public void Update(Response response)
        {
            TotalRequests++;
            if (response.IsSuccess)
                SuccessfulRequests++;
            else
                FailedRequests++;

            _totalLatencySum += response.LatencyMs;
            AverageLatencyMs = _totalLatencySum / TotalRequests;

            if (response.LatencyMs > MaxLatencyMs)
                MaxLatencyMs = response.LatencyMs;

            _requestTimestamps.Enqueue(DateTime.Now);
            CleanOldTimestamps();
        }

        private void CleanOldTimestamps()
        {
            var cutoffTime = DateTime.Now.AddSeconds(-LOAD_WINDOW_SECONDS);
            while (_requestTimestamps.Count > 0 && _requestTimestamps.Peek() < cutoffTime)
            {
                _requestTimestamps.Dequeue();
            }
        }
    }

    public interface IMetricsCollector
    {
        void RegisterService(IService service);
        void Record(Request request, Response response);
        IReadOnlyCollection<ServiceMetrics> GetCurrentMetrics();
    }

    public class InMemoryMetricsCollector : IMetricsCollector
    {
        private readonly Dictionary<string, ServiceMetrics> _metricsByService = new Dictionary<string, ServiceMetrics>();

        public void RegisterService(IService service)
        {
            if (!_metricsByService.ContainsKey(service.Name))
                _metricsByService[service.Name] = new ServiceMetrics(service.Name);
        }

        public void Record(Request request, Response response)
        {
            if (_metricsByService.TryGetValue(request.ServiceName, out var metrics))
                metrics.Update(response);
        }

        public IReadOnlyCollection<ServiceMetrics> GetCurrentMetrics()
        {
            return _metricsByService.Values;
        }
    }

    // ================================
    // 5. БАЗОВАЯ ОЦЕНКА "ЗДОРОВЬЯ" СЕРВИСА
    // ================================

    public enum ServiceHealth
    {
        Healthy,
        Degraded,
        Unhealthy
    }

    public interface IHealthEvaluationStrategy
    {
        ServiceHealth Evaluate(ServiceMetrics metrics);
        string StrategyName { get; }
        (double healthyError, double degradedError, int healthyLatency, int degradedLatency) GetCurrentThresholds(double currentLoad);
    }

    public class StaticHealthEvaluator : IHealthEvaluationStrategy
    {
        public string StrategyName => "Статичная оценка";

        public double MaxHealthyErrorRate { get; set; } = 5.0;
        public double MaxDegradedErrorRate { get; set; } = 20.0;

        public int MaxHealthyLatencyMs { get; set; } = 150;
        public int MaxDegradedLatencyMs { get; set; } = 400;

        public ServiceHealth Evaluate(ServiceMetrics metrics)
        {
            bool isLatencyHealthy = metrics.AverageLatencyMs <= MaxHealthyLatencyMs;
            bool isLatencyDegraded = metrics.AverageLatencyMs <= MaxDegradedLatencyMs;

            bool isErrorRateHealthy = metrics.ErrorRate <= MaxHealthyErrorRate;
            bool isErrorRateDegraded = metrics.ErrorRate <= MaxDegradedErrorRate;

            if (isLatencyHealthy && isErrorRateHealthy)
                return ServiceHealth.Healthy;

            if (isLatencyDegraded && isErrorRateDegraded)
                return ServiceHealth.Degraded;

            return ServiceHealth.Unhealthy;
        }

        public (double healthyError, double degradedError, int healthyLatency, int degradedLatency) GetCurrentThresholds(double currentLoad)
        {
            return (MaxHealthyErrorRate, MaxDegradedErrorRate, MaxHealthyLatencyMs, MaxDegradedLatencyMs);
        }
    }

    // ================================
    // 6. АДАПТИВНАЯ СТРАТЕГИЯ ОЦЕНКИ ЗДОРОВЬЯ
    // ================================

    public class AdaptiveHealthEvaluator : IHealthEvaluationStrategy
    {
        public string StrategyName => "Адаптивная оценка";

        private const double BASE_MAX_HEALTHY_ERROR_RATE = 5.0;
        private const double BASE_MAX_DEGRADED_ERROR_RATE = 20.0;
        private const int BASE_MAX_HEALTHY_LATENCY_MS = 150;
        private const int BASE_MAX_DEGRADED_LATENCY_MS = 400;

        // Пороги нагрузки в запросах в секунду
        private const double LOW_LOAD_THRESHOLD = 0.5;   // Менее 0.5 запроса в секунду - низкая нагрузка
        private const double HIGH_LOAD_THRESHOLD = 2.0;  // Более 2 запросов в секунду - высокая нагрузка

        private const double LOW_LOAD_FACTOR = 0.7;     // При низкой нагрузке пороги снижаются на 30%
        private const double NORMAL_LOAD_FACTOR = 1.0;  // При нормальной нагрузке базовые пороги
        private const double HIGH_LOAD_FACTOR = 1.5;    // При высокой нагрузке пороги увеличиваются на 50%

        public ServiceHealth Evaluate(ServiceMetrics metrics)
        {
            double currentLoad = metrics.CurrentLoadPerSecond;
            double loadFactor = GetLoadFactor(currentLoad);

            double adaptiveHealthyErrorRate = BASE_MAX_HEALTHY_ERROR_RATE * loadFactor;
            double adaptiveDegradedErrorRate = BASE_MAX_DEGRADED_ERROR_RATE * loadFactor;
            double adaptiveHealthyLatency = BASE_MAX_HEALTHY_LATENCY_MS * loadFactor;
            double adaptiveDegradedLatency = BASE_MAX_DEGRADED_LATENCY_MS * loadFactor;

            bool isLatencyHealthy = metrics.AverageLatencyMs <= adaptiveHealthyLatency;
            bool isLatencyDegraded = metrics.AverageLatencyMs <= adaptiveDegradedLatency;

            bool isErrorRateHealthy = metrics.ErrorRate <= adaptiveHealthyErrorRate;
            bool isErrorRateDegraded = metrics.ErrorRate <= adaptiveDegradedErrorRate;

            if (isLatencyHealthy && isErrorRateHealthy)
                return ServiceHealth.Healthy;

            if (isLatencyDegraded && isErrorRateDegraded)
                return ServiceHealth.Degraded;

            return ServiceHealth.Unhealthy;
        }

        private double GetLoadFactor(double currentLoad)
        {
            if (currentLoad < LOW_LOAD_THRESHOLD)
                return LOW_LOAD_FACTOR;
            else if (currentLoad > HIGH_LOAD_THRESHOLD)
                return HIGH_LOAD_FACTOR;
            else
                return NORMAL_LOAD_FACTOR;
        }

        public (double healthyError, double degradedError, int healthyLatency, int degradedLatency)
            GetCurrentThresholds(double currentLoad)
        {
            double loadFactor = GetLoadFactor(currentLoad);
            return (
                BASE_MAX_HEALTHY_ERROR_RATE * loadFactor,
                BASE_MAX_DEGRADED_ERROR_RATE * loadFactor,
                (int)(BASE_MAX_HEALTHY_LATENCY_MS * loadFactor),
                (int)(BASE_MAX_DEGRADED_LATENCY_MS * loadFactor)
            );
        }
    }

    // ================================
    // 7. СЕРВИС ДЛЯ ВЫВОДА МЕТРИК
    // ================================

    public class MetricsReporter
    {
        private readonly IMetricsCollector _metricsCollector;
        private readonly IHealthEvaluationStrategy _staticEvaluator;
        private readonly IHealthEvaluationStrategy _adaptiveEvaluator;

        public MetricsReporter(IMetricsCollector metricsCollector)
        {
            _metricsCollector = metricsCollector;
            _staticEvaluator = new StaticHealthEvaluator();
            _adaptiveEvaluator = new AdaptiveHealthEvaluator();
        }

        public void PrintHeader(string title)
        {
            Console.WriteLine("\n" + new string('═', 80));
            Console.WriteLine($"  {title}");
            Console.WriteLine(new string('═', 80));
        }

        public void PrintSimpleMetrics()
        {
            PrintHeader("ОБРАБОТКА ЗАПРОСОВ");

            foreach (var metrics in _metricsCollector.GetCurrentMetrics())
            {
                Console.WriteLine($"\n📊 {metrics.ServiceName}:");
                Console.WriteLine($"   └─ Всего запросов: {metrics.TotalRequests}");
                Console.WriteLine($"   ├─ Успешно: {metrics.SuccessfulRequests} ({metrics.ErrorRate:F1}% ошибок)");
                Console.WriteLine($"   ├─ Задержка: средняя {metrics.AverageLatencyMs:F0}мс, макс {metrics.MaxLatencyMs}мс");
                Console.WriteLine($"   └─ Нагрузка: {metrics.CurrentLoadPerSecond:F2} запр/сек");
            }
        }

        public void PrintDetailedMetrics(int requestNumber)
        {
            PrintHeader($"МЕТРИКИ ПОСЛЕ {requestNumber} ЗАПРОСОВ");

            Console.WriteLine("┌──────────────┬─────────┬──────────┬─────────┬────────────┬─────────────┬────────────┐");
            Console.WriteLine("│   Сервис     │ Запросы │ Успешно  │ Ошибки  │ % Ошибок   │ Задержка    │ Нагрузка   │");
            Console.WriteLine("│              │         │          │         │            │ ср. / макс. │ запр/сек   │");
            Console.WriteLine("├──────────────┼─────────┼──────────┼─────────┼────────────┼─────────────┼────────────┤");

            foreach (var metrics in _metricsCollector.GetCurrentMetrics())
            {
                Console.WriteLine($"│ {metrics.ServiceName,-12} │ {metrics.TotalRequests,7} │ {metrics.SuccessfulRequests,8} │ {metrics.FailedRequests,7} │ {metrics.ErrorRate,6:F2}% │ " +
                                $"{metrics.AverageLatencyMs,4:F0}/{metrics.MaxLatencyMs,-4}мс │ {metrics.CurrentLoadPerSecond,6:F2} │");
            }

            Console.WriteLine("└──────────────┴─────────┴──────────┴─────────┴────────────┴─────────────┴────────────┘");
        }

        public void PrintHealthComparison()
        {
            PrintHeader("СРАВНЕНИЕ ОЦЕНКИ СОСТОЯНИЯ");

            Console.WriteLine("┌──────────────┬────────────────────┬────────────────────┬──────────┬──────────────────────────┐");
            Console.WriteLine("│   Сервис     │   Статичная оценка │  Адаптивная оценка │ Разница  │      Обоснование        │");
            Console.WriteLine("├──────────────┼────────────────────┼────────────────────┼──────────┼──────────────────────────┤");

            foreach (var metrics in _metricsCollector.GetCurrentMetrics())
            {
                var staticHealth = _staticEvaluator.Evaluate(metrics);
                var adaptiveHealth = _adaptiveEvaluator.Evaluate(metrics);

                string staticStr = GetHealthIcon(staticHealth) + " " + HealthToString(staticHealth);
                string adaptiveStr = GetHealthIcon(adaptiveHealth) + " " + HealthToString(adaptiveHealth);
                string diff = GetHealthDifference(staticHealth, adaptiveHealth);
                string explanation = GetHealthExplanation(metrics, staticHealth, adaptiveHealth);

                Console.WriteLine($"│ {metrics.ServiceName,-12} │ {staticStr,-18} │ {adaptiveStr,-18} │ {diff,-8} │ {explanation,-24} │");
            }

            Console.WriteLine("└──────────────┴────────────────────┴────────────────────┴──────────┴──────────────────────────┘");
        }

        public void PrintAdaptiveThresholds()
        {
            PrintHeader("АДАПТИВНЫЕ ПОРОГИ ЗДОРОВЬЯ");

            Console.WriteLine("┌──────────────┬────────────┬─────────┬──────────────────────────┬──────────────────────────┐");
            Console.WriteLine("│   Сервис     │ Нагрузка   │ Фактор  │    Здоровый порог        │   Деградированный порог  │");
            Console.WriteLine("│              │ запр/сек   │         │  (ошибки ≤%, задержка ≤мс)│ (ошибки ≤%, задержка ≤мс)│");
            Console.WriteLine("├──────────────┼────────────┼─────────┼──────────────────────────┼──────────────────────────┤");

            foreach (var metrics in _metricsCollector.GetCurrentMetrics())
            {
                double load = metrics.CurrentLoadPerSecond;
                double factor = GetLoadFactor(load);
                var thresholds = _adaptiveEvaluator.GetCurrentThresholds(load);

                string loadLevel = GetLoadLevel(load);
                string healthyThresholds = $"≤{thresholds.healthyError:F1}%, ≤{thresholds.healthyLatency}мс";
                string degradedThresholds = $"≤{thresholds.degradedError:F1}%, ≤{thresholds.degradedLatency}мс";

                Console.WriteLine($"│ {metrics.ServiceName,-12} │ {load,6:F2} ({loadLevel,-3}) │ {factor,5:F2}x │ {healthyThresholds,-24} │ {degradedThresholds,-24} │");
            }

            Console.WriteLine("└──────────────┴────────────┴─────────┴──────────────────────────┴──────────────────────────┘");
        }

        private string GetHealthIcon(ServiceHealth health)
        {
            return health switch
            {
                ServiceHealth.Healthy => "✅",
                ServiceHealth.Degraded => "⚠️",
                ServiceHealth.Unhealthy => "❌",
                _ => "❓"
            };
        }

        private string HealthToString(ServiceHealth health)
        {
            return health switch
            {
                ServiceHealth.Healthy => "Healthy",
                ServiceHealth.Degraded => "Degraded",
                ServiceHealth.Unhealthy => "Unhealthy",
                _ => "Unknown"
            };
        }

        private string GetHealthDifference(ServiceHealth staticHealth, ServiceHealth adaptiveHealth)
        {
            if (staticHealth == adaptiveHealth) return "=";
            if (adaptiveHealth < staticHealth) return "↑ лучше";
            return "↓ хуже";
        }

        private string GetHealthExplanation(ServiceMetrics metrics, ServiceHealth staticHealth, ServiceHealth adaptiveHealth)
        {
            if (staticHealth == adaptiveHealth)
                return "Оценки совпадают";

            double load = metrics.CurrentLoadPerSecond;
            string loadLevel = GetLoadLevel(load);

            if (adaptiveHealth == ServiceHealth.Healthy && staticHealth != ServiceHealth.Healthy)
                return $"При {loadLevel} нагрузке";
            else if (adaptiveHealth == ServiceHealth.Unhealthy && staticHealth != ServiceHealth.Unhealthy)
                return $"При {loadLevel} нагрузке";
            else
                return $"Адаптация под {loadLevel} нагрузку";
        }

        private double GetLoadFactor(double load)
        {
            if (load < 0.5) return 0.7;
            if (load > 2.0) return 1.5;
            return 1.0;
        }

        private string GetLoadLevel(double load)
        {
            if (load < 0.5) return "низ";
            if (load > 2.0) return "выс";
            return "норм";
        }
    }

    // ================================
    // 8. ГЛАВНЫЙ МОДУЛЬ
    // ================================

    public class Program
    {
        private static readonly Random _random = new Random();

        public static void Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.WriteLine("╔══════════════════════════════════════════════════════════════════════════════╗");
            Console.WriteLine("║                  СИСТЕМА МОНИТОРИНГА С АДАПТИВНЫМИ МЕТРИКАМИ                ║");
            Console.WriteLine("╚══════════════════════════════════════════════════════════════════════════════╝\n");

            Console.WriteLine("📌 Настройки моделирования:");
            Console.WriteLine("   • FastService: базовая задержка 50мс, 5% ошибок");
            Console.WriteLine("   • SlowService: базовая задержка 200мс, 15% ошибок");
            Console.WriteLine("   • Всего запросов: 100");
            Console.WriteLine("   • Пауза между запросами: 50-150мс (имитация реальной нагрузки)\n");

            // Настройки
            int totalRequests = 100;
            int metricsInterval = 25;

            // Инициализация
            IService fastService = new FastService();
            IService slowService = new SlowService();

            IMetricsCollector metricsCollector = new InMemoryMetricsCollector();
            metricsCollector.RegisterService(fastService);
            metricsCollector.RegisterService(slowService);

            MetricsReporter reporter = new MetricsReporter(metricsCollector);

            // Генерация запросов
            List<Request> requests = GenerateRequests(totalRequests);

            Console.WriteLine("🚀 ЗАПУСК ОБРАБОТКИ 100 ЗАПРОСОВ\n");

            // Обработка запросов с паузами
            for (int i = 0; i < requests.Count; i++)
            {
                Request request = requests[i];
                IService service = request.ServiceName == fastService.Name ? fastService : slowService;

                // Выводим группу запросов каждые 10
                if (i % 10 == 0 && i > 0)
                {
                    Console.WriteLine($"\n📦 Группа запросов {i}-{Math.Min(i + 9, totalRequests)}");
                }

                Response response = service.Process(request);
                metricsCollector.Record(request, response);

                // Пауза между запросами (имитация реального времени)
                if (i < requests.Count - 1)
                {
                    Thread.Sleep(_random.Next(50, 150));
                }

                // Вывод метрик с заданным интервалом
                if ((i + 1) % metricsInterval == 0 && i < requests.Count - 1)
                {
                    reporter.PrintDetailedMetrics(i + 1);
                    reporter.PrintHealthComparison();
                    reporter.PrintAdaptiveThresholds();
                    Console.WriteLine("\n⏳ Продолжение обработки запросов...\n");
                }
            }

            // Финальный вывод
            Console.WriteLine("\n" + new string('★', 80));
            Console.WriteLine("                      ВСЕ 100 ЗАПРОСОВ УСПЕШНО ОБРАБОТАНЫ!");
            Console.WriteLine(new string('★', 80) + "\n");

            reporter.PrintSimpleMetrics();
            reporter.PrintDetailedMetrics(totalRequests);
            reporter.PrintHealthComparison();
            reporter.PrintAdaptiveThresholds();

            // Итоговый анализ
            PrintFinalAnalysis(metricsCollector);

            Console.WriteLine("\n" + new string('=', 80));
            Console.WriteLine("🏁 МОДЕЛИРОВАНИЕ ЗАВЕРШЕНО");
            Console.WriteLine(new string('=', 80));
        }

        private static List<Request> GenerateRequests(int count)
        {
            var requests = new List<Request>();

            
            for (int i = 0; i < count; i++)
            {
                string serviceName = _random.Next(100) < 60 ? "FastService" : "SlowService";
                int payloadSize = serviceName == "FastService"
                    ? _random.Next(50, 300)    // Меньшие запросы
                    : _random.Next(200, 800);  // Большие запросы

                requests.Add(new Request(serviceName, payloadSize));
            }

            return requests;
        }

        private static void PrintFinalAnalysis(IMetricsCollector metricsCollector)
        {
            Console.WriteLine("\n" + new string('▄', 80));
            Console.WriteLine("📈 ИТОГОВЫЙ АНАЛИЗ РАБОТЫ СИСТЕМЫ");
            Console.WriteLine(new string('▄', 80));

            var staticEvaluator = new StaticHealthEvaluator();
            var adaptiveEvaluator = new AdaptiveHealthEvaluator();

            Console.WriteLine("\n┌──────────────────────────────────────────────────────────────────────────────┐");
            Console.WriteLine("│                           СВОДНАЯ ИНФОРМАЦИЯ                                │");
            Console.WriteLine("├──────────────────────┬──────────────────────┬───────────────────────────────┤");

            foreach (var metrics in metricsCollector.GetCurrentMetrics())
            {
                var staticHealth = staticEvaluator.Evaluate(metrics);
                var adaptiveHealth = adaptiveEvaluator.Evaluate(metrics);

                Console.WriteLine($"│ 📍 {metrics.ServiceName,-15} │ 👥 {metrics.TotalRequests,5} запросов     │ 📊 {metrics.ErrorRate,5:F1}% ошибок       │");
                Console.WriteLine($"│ 🚀 Ср.задержка: {metrics.AverageLatencyMs,4:F0}мс │ ⏱️ Макс: {metrics.MaxLatencyMs,4}мс       │ 📈 Нагрузка: {metrics.CurrentLoadPerSecond,5:F2} запр/сек │");
                Console.WriteLine($"│ 🎯 Статичная оценка: {GetHealthIcon(staticHealth)} {HealthToString(staticHealth),-10} │ 🎯 Адаптивная: {GetHealthIcon(adaptiveHealth)} {HealthToString(adaptiveHealth),-10} │");

                if (staticHealth != adaptiveHealth)
                {
                    string direction = adaptiveHealth < staticHealth ? "улучшила" : "ухудшила";
                    Console.WriteLine($"│ 🔄 Адаптивная система {direction,-8} оценку │ При нагрузке {metrics.CurrentLoadPerSecond:F2} запр/сек │");
                }

                Console.WriteLine("├──────────────────────┴──────────────────────┴───────────────────────────────┤");
            }

            Console.WriteLine("│                                                                              │");
            Console.WriteLine("│ 📌 ВЫВОД: Адаптивная система учитывает реальную нагрузку и более точно       │");
            Console.WriteLine("│       отражает состояние сервисов в условиях изменяющейся нагрузки           │");
            Console.WriteLine("└──────────────────────────────────────────────────────────────────────────────┘");
        }

        private static string GetHealthIcon(ServiceHealth health)
        {
            return health switch
            {
                ServiceHealth.Healthy => "✅",
                ServiceHealth.Degraded => "⚠️",
                ServiceHealth.Unhealthy => "❌",
                _ => "❓"
            };
        }

        private static string HealthToString(ServiceHealth health)
        {
            return health switch
            {
                ServiceHealth.Healthy => "Healthy",
                ServiceHealth.Degraded => "Degraded",
                ServiceHealth.Unhealthy => "Unhealthy",
                _ => "Unknown"
            };
        }
    }
}