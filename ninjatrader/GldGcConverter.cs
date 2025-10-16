using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
using System.Windows.Media;

namespace NinjaTrader.NinjaScript.Indicators
{
    public class GldGcConverter : Indicator
    {
        private readonly List<double> gldWindow = new List<double>();
        private readonly List<double> gcWindow = new List<double>();
        private readonly List<string> levelLineTags = new List<string>();
        private readonly List<string> levelTextTags = new List<string>();
        private double alphaStored = double.NaN;
        private double betaStored = double.NaN;
        private double r2Stored = double.NaN;
        private double alphaInverse = double.NaN;
        private double betaInverse = double.NaN;
        private int nStored;
        private DateTime lastUpdateTime = Core.Globals.MinDate;
        private int gldSeriesIndex = -1;
        private int gcCalibSeriesIndex = 0;

        private const string InfoTag = "GLD_GC_INFO";
        private const string StatusTag = "GLD_GC_STATUS";
        private const double VarianceThreshold = 1e-10;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "Convertit des niveaux GLD en équivalents GC via une régression linéaire roulante.";
                Name = "GLD→GC Converter";
                Calculate = Calculate.OnBarClose;
                IsOverlay = true;
                DisplayName = Name;
                DrawOnPricePanel = true;
                IsSuspendedWhileInactive = true;

                GldInstrument = "GLD";
                GcInstrument = "GCZ25";
                UseChartTimeframe = false;
                CalibrationPeriodType = BarsPeriodType.Day;
                CalibrationPeriodValue = 1;
                CalibrationLength = 60;
                OutlierZ = 0;
                FreezeCoefficients = false;
                UseManualCoefficients = false;
                AlphaManual = 0.0;
                BetaManual = 1.0;
                LevelsGldCsv = string.Empty;
                LevelsGcCsv = string.Empty;
                RoundToTick = 0.1;
                ShowSpotConverted = true;
                PlotInverse = false;

                AddPlot(Brushes.Gold, "GLDSpotConverti");
                AddPlot(Brushes.MediumPurple, "GCversGLD");
            }
            else if (State == State.Configure)
            {
                if (UseChartTimeframe)
                {
                    AddDataSeries(GldInstrument, BarsPeriod.BarsPeriodType, BarsPeriod.Value);
                    gldSeriesIndex = 1;
                    gcCalibSeriesIndex = 0;
                }
                else
                {
                    AddDataSeries(GldInstrument, CalibrationPeriodType, CalibrationPeriodValue);
                    AddDataSeries(GcInstrument, CalibrationPeriodType, CalibrationPeriodValue);
                    gldSeriesIndex = 1;
                    gcCalibSeriesIndex = 2;
                }
            }
            else if (State == State.DataLoaded)
            {
                if (UseChartTimeframe)
                {
                    gldSeriesIndex = 1;
                    gcCalibSeriesIndex = 0;
                }
                else
                {
                    gldSeriesIndex = 1;
                    gcCalibSeriesIndex = 2;
                }
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress == gcCalibSeriesIndex)
            {
                ProcessCalibrationBar();
            }

            if (BarsInProgress != 0)
                return;

            UpdatePlotsAndDrawings();
        }

        private void ProcessCalibrationBar()
        {
            if (gldSeriesIndex < 0 || gcCalibSeriesIndex < 0)
                return;

            if (CurrentBars[gldSeriesIndex] <= 0 || CurrentBars[gcCalibSeriesIndex] <= 0)
                return;

            double gldClose = Closes[gldSeriesIndex][0];
            double gcClose = Closes[gcCalibSeriesIndex][0];
            if (double.IsNaN(gldClose) || double.IsNaN(gcClose))
                return;

            DateTime gldTime = Times[gldSeriesIndex][0];
            DateTime gcTime = Times[gcCalibSeriesIndex][0];
            if (gldTime != gcTime)
                return;

            gldWindow.Add(gldClose);
            gcWindow.Add(gcClose);

            if (gldWindow.Count > CalibrationLength)
            {
                int removeCount = gldWindow.Count - CalibrationLength;
                gldWindow.RemoveRange(0, removeCount);
                gcWindow.RemoveRange(0, removeCount);
            }

            if (gldWindow.Count < CalibrationLength)
            {
                return;
            }

            if (UseManualCoefficients)
                return;

            RegressionStats stats;
            if (!TryComputeRegression(gldWindow, gcWindow, OutlierZ, out stats))
                return;

            bool allowUpdate = !FreezeCoefficients || double.IsNaN(alphaStored) || double.IsNaN(betaStored);
            if (allowUpdate)
            {
                alphaStored = stats.Alpha;
                betaStored = stats.Beta;
                r2Stored = stats.R2;
                nStored = stats.Count;
                alphaInverse = stats.AlphaInverse;
                betaInverse = stats.BetaInverse;
                lastUpdateTime = gcTime;
            }
            else
            {
                // Even when frozen, keep inverse stats for display if valid
                if (!double.IsNaN(stats.AlphaInverse) && !double.IsNaN(stats.BetaInverse))
                {
                    alphaInverse = stats.AlphaInverse;
                    betaInverse = stats.BetaInverse;
                }
            }
        }

        private void UpdatePlotsAndDrawings()
        {
            double alphaEff;
            double betaEff;
            double r2Eff;
            int nEff;

            if (UseManualCoefficients)
            {
                alphaEff = AlphaManual;
                betaEff = BetaManual;
                r2Eff = double.NaN;
                nEff = CalibrationLength;
                if (Math.Abs(betaEff) > double.Epsilon)
                {
                    alphaInverse = -alphaEff / betaEff;
                    betaInverse = 1.0 / betaEff;
                }
                else
                {
                    alphaInverse = double.NaN;
                    betaInverse = double.NaN;
                }
            }
            else
            {
                alphaEff = alphaStored;
                betaEff = betaStored;
                r2Eff = r2Stored;
                nEff = nStored;
            }

            bool insufficient = double.IsNaN(alphaEff) || double.IsNaN(betaEff) || nEff < 2;

            if (ShowSpotConverted && !insufficient && CurrentBars[gldSeriesIndex] > 0)
            {
                double gldClose = Closes[gldSeriesIndex][0];
                Values[0][0] = alphaEff + betaEff * gldClose;
            }
            else
            {
                Values[0][0] = double.NaN;
            }

            if (PlotInverse && !double.IsNaN(alphaInverse) && !double.IsNaN(betaInverse))
            {
                Values[1][0] = alphaInverse + betaInverse * Closes[0][0];
            }
            else
            {
                Values[1][0] = double.NaN;
            }

            UpdateLevelLines(insufficient, alphaEff, betaEff, r2Eff);
            UpdateInfoPanel(insufficient, alphaEff, betaEff, r2Eff, nEff);
        }

        private void UpdateInfoPanel(bool insufficient, double alphaEff, double betaEff, double r2Eff, int nEff)
        {
            string status;
            Brush statusBrush;
            if (UseManualCoefficients)
            {
                status = "Coeffs manuels";
                statusBrush = Brushes.Goldenrod;
            }
            else if (insufficient)
            {
                status = "Calibration insuffisante";
                statusBrush = Brushes.Red;
            }
            else if (!double.IsNaN(r2Eff) && r2Eff < 0.2)
            {
                status = "R² faible";
                statusBrush = Brushes.OrangeRed;
            }
            else
            {
                status = "OK";
                statusBrush = Brushes.LimeGreen;
            }

            string lastUpdate = lastUpdateTime == Core.Globals.MinDate ? "n/a" : lastUpdateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            string tf = GetCalibrationTimeframeLabel();
            string alphaText = double.IsNaN(alphaEff) ? "n/a" : alphaEff.ToString("F4", CultureInfo.InvariantCulture);
            string betaText = double.IsNaN(betaEff) ? "n/a" : betaEff.ToString("F4", CultureInfo.InvariantCulture);
            string r2Text = double.IsNaN(r2Eff) ? "n/a" : r2Eff.ToString("F4", CultureInfo.InvariantCulture);

            string infoText = string.Format(CultureInfo.InvariantCulture,
                "α={0}  β={1}\nR²={2}  N={3}\nTF={4}\nMaj={5}\nStatut: {6}",
                alphaText,
                betaText,
                r2Text,
                nEff,
                tf,
                lastUpdate,
                status);

            List<LevelDefinition> gcLevels = ParseLevels(LevelsGcCsv, "GC ");
            if (gcLevels.Count > 0 && !double.IsNaN(alphaInverse) && !double.IsNaN(betaInverse))
            {
                string conversions = string.Join(", ", gcLevels.Select(l => string.Format(CultureInfo.InvariantCulture, "{0}:{1:F2}", l.Label, alphaInverse + betaInverse * l.Value)));
                infoText += string.Format(CultureInfo.InvariantCulture, "\nGC→GLD: {0}", conversions);
            }

            Draw.TextFixed(this, InfoTag, infoText, TextPosition.TopRight, Brushes.White, new SimpleFont("Segoe UI", 12), Brushes.Black, Brushes.Black, 0);
            var statusFont = new SimpleFont("Segoe UI", 12) { Bold = true };
            Draw.TextFixed(this, StatusTag, status, TextPosition.BottomRight, statusBrush, statusFont, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void UpdateLevelLines(bool insufficient, double alphaEff, double betaEff, double r2Eff)
        {
            if (insufficient || double.IsNaN(alphaEff) || double.IsNaN(betaEff))
            {
                ClearLevelDrawObjects();
                return;
            }

            List<LevelDefinition> levels = ParseLevels(LevelsGldCsv, "GLD ");
            int index = 0;
            foreach (LevelDefinition level in levels)
            {
                double gcLevel = alphaEff + betaEff * level.Value;
                gcLevel = RoundLevel(gcLevel, RoundToTick);
                string lineTag = $"GC_LEVEL_{index}";
                string textTag = $"GC_LEVEL_TEXT_{index}";
                Brush brush = BrushForLabel(level.Label);
                HorizontalLine line = Draw.HorizontalLine(this, lineTag, gcLevel, brush);
                if (line != null)
                {
                    line.Text = string.Format(CultureInfo.InvariantCulture, "{0} → GC {1:F2}", level.Label, gcLevel);
                    line.DashStyleHelper = DashStyleHelper.Solid;
                    line.Width = 2;
                }
                string lineText = string.Format(CultureInfo.InvariantCulture,
                    "{0} → GC {1:F2}\nα={2:F4} β={3:F4} R²={4}",
                    level.Label,
                    gcLevel,
                    alphaEff,
                    betaEff,
                    double.IsNaN(r2Eff) ? "n/a" : r2Eff.ToString("F4", CultureInfo.InvariantCulture));
                Draw.Text(this, textTag, false, lineText, 0, gcLevel, 0, brush, new SimpleFont("Segoe UI", 12), TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
                EnsureTagTracked(lineTag, textTag, index);
                index++;
            }

            TrimExtraTags(index);
        }

        private void EnsureTagTracked(string lineTag, string textTag, int index)
        {
            if (index >= levelLineTags.Count)
            {
                levelLineTags.Add(lineTag);
                levelTextTags.Add(textTag);
            }
            else
            {
                levelLineTags[index] = lineTag;
                levelTextTags[index] = textTag;
            }
        }

        private void TrimExtraTags(int keep)
        {
            while (levelLineTags.Count > keep)
            {
                string tag = levelLineTags[levelLineTags.Count - 1];
                RemoveDrawObject(tag);
                levelLineTags.RemoveAt(levelLineTags.Count - 1);
            }

            while (levelTextTags.Count > keep)
            {
                string tag = levelTextTags[levelTextTags.Count - 1];
                RemoveDrawObject(tag);
                levelTextTags.RemoveAt(levelTextTags.Count - 1);
            }
        }

        private void ClearLevelDrawObjects()
        {
            foreach (string tag in levelLineTags)
                RemoveDrawObject(tag);
            foreach (string tag in levelTextTags)
                RemoveDrawObject(tag);
            levelLineTags.Clear();
            levelTextTags.Clear();
        }

        private bool TryComputeRegression(IList<double> xs, IList<double> ys, double zThresh, out RegressionStats stats)
        {
            stats = new RegressionStats();
            int count = Math.Min(xs.Count, ys.Count);
            if (count < 2)
                return false;

            double sumX = 0.0;
            double sumY = 0.0;
            double sumX2 = 0.0;
            double sumY2 = 0.0;
            for (int i = 0; i < count; i++)
            {
                double xv = xs[i];
                double yv = ys[i];
                sumX += xv;
                sumY += yv;
                sumX2 += xv * xv;
                sumY2 += yv * yv;
            }

            double meanX = sumX / count;
            double meanY = sumY / count;
            double varX = Math.Max(sumX2 / count - meanX * meanX, 0);
            double varY = Math.Max(sumY2 / count - meanY * meanY, 0);
            double stdX = varX > 0 ? Math.Sqrt(varX) : 0;
            double stdY = varY > 0 ? Math.Sqrt(varY) : 0;

            List<int> keepIndexes = new List<int>(count);
            for (int i = 0; i < count; i++)
            {
                double xv = xs[i];
                double yv = ys[i];
                bool keep = true;
                if (zThresh > 0)
                {
                    double zx = stdX > 0 ? (xv - meanX) / stdX : 0;
                    double zy = stdY > 0 ? (yv - meanY) / stdY : 0;
                    if (Math.Abs(zx) > zThresh || Math.Abs(zy) > zThresh)
                        keep = false;
                }

                if (keep)
                    keepIndexes.Add(i);
            }

            if (keepIndexes.Count < 2)
                return false;

            double filteredSumX = 0.0;
            double filteredSumY = 0.0;
            double filteredSumXY = 0.0;
            double filteredSumX2 = 0.0;
            double filteredSumY2 = 0.0;
            foreach (int idx in keepIndexes)
            {
                double xv = xs[idx];
                double yv = ys[idx];
                filteredSumX += xv;
                filteredSumY += yv;
                filteredSumXY += xv * yv;
                filteredSumX2 += xv * xv;
                filteredSumY2 += yv * yv;
            }

            int filteredCount = keepIndexes.Count;
            double filteredMeanX = filteredSumX / filteredCount;
            double filteredMeanY = filteredSumY / filteredCount;
            double cov = filteredSumXY / filteredCount - filteredMeanX * filteredMeanY;
            double filteredVarX = Math.Max(filteredSumX2 / filteredCount - filteredMeanX * filteredMeanX, 0);
            double filteredVarY = Math.Max(filteredSumY2 / filteredCount - filteredMeanY * filteredMeanY, 0);

            if (filteredVarX <= VarianceThreshold)
                return false;

            double beta = cov / filteredVarX;
            double alpha = filteredMeanY - beta * filteredMeanX;
            double corr = (filteredVarX > 0 && filteredVarY > 0) ? cov / Math.Sqrt(filteredVarX * filteredVarY) : double.NaN;
            double r2 = double.IsNaN(corr) ? double.NaN : corr * corr;

            stats.Alpha = alpha;
            stats.Beta = beta;
            stats.R2 = r2;
            stats.Count = filteredCount;
            stats.MeanX = filteredMeanX;
            stats.MeanY = filteredMeanY;
            stats.VarX = filteredVarX;
            stats.VarY = filteredVarY;
            stats.Covariance = cov;
            stats.AlphaInverse = filteredVarY > VarianceThreshold ? filteredMeanX - (cov / filteredVarY) * filteredMeanY : double.NaN;
            stats.BetaInverse = filteredVarY > VarianceThreshold ? cov / filteredVarY : double.NaN;
            return true;
        }

        private string GetCalibrationTimeframeLabel()
        {
            if (UseChartTimeframe)
                return string.Format(CultureInfo.InvariantCulture, "{0} {1}", BarsPeriod.Value, BarsPeriod.BarsPeriodType);

            return string.Format(CultureInfo.InvariantCulture, "{0} {1}", CalibrationPeriodValue, CalibrationPeriodType);
        }

        private static Brush BrushForLabel(string label)
        {
            string lower = (label ?? string.Empty).ToLowerInvariant();
            if (lower.Contains("zero"))
                return Brushes.DarkOrange;
            if (lower.Contains("pos") || lower.Contains("long"))
                return Brushes.Teal;
            if (lower.Contains("neg") || lower.Contains("short"))
                return Brushes.IndianRed;
            if (lower.Contains("gex"))
                return Brushes.DodgerBlue;
            return Brushes.Gray;
        }

        private static double RoundLevel(double price, double tick)
        {
            if (tick <= 0)
                return price;
            return Math.Round(price / tick, MidpointRounding.AwayFromZero) * tick;
        }

        private List<LevelDefinition> ParseLevels(string csv, string defaultPrefix)
        {
            List<LevelDefinition> levels = new List<LevelDefinition>();
            if (string.IsNullOrWhiteSpace(csv))
                return levels;

            string[] parts = csv.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in parts)
            {
                string trimmed = raw.Trim();
                if (trimmed.Length == 0)
                    continue;

                string label = trimmed;
                string valueText = trimmed;
                int atIndex = trimmed.IndexOf('@');
                if (atIndex >= 0)
                {
                    label = trimmed.Substring(0, atIndex).Trim();
                    valueText = trimmed.Substring(atIndex + 1).Trim();
                }
                else
                {
                    label = (defaultPrefix ?? string.Empty) + trimmed;
                }

                if (double.TryParse(valueText, NumberStyles.Any, CultureInfo.InvariantCulture, out double value))
                {
                    string fallbackLabel = string.IsNullOrWhiteSpace(defaultPrefix) ? valueText : (defaultPrefix + valueText);
                    levels.Add(new LevelDefinition { Label = string.IsNullOrWhiteSpace(label) ? fallbackLabel : label, Value = value });
                }
            }

            return levels;
        }

        private class LevelDefinition
        {
            public string Label { get; set; }
            public double Value { get; set; }
        }

        private class RegressionStats
        {
            public double Alpha;
            public double Beta;
            public double R2;
            public double MeanX;
            public double MeanY;
            public double VarX;
            public double VarY;
            public double Covariance;
            public int Count;
            public double AlphaInverse;
            public double BetaInverse;
        }

        #region Properties

        [NinjaScriptProperty]
        [Display(Name = "Symbole GLD", Order = 0, GroupName = "Paramètres")]
        public string GldInstrument { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Symbole GC", Order = 1, GroupName = "Paramètres")]
        public string GcInstrument { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Utiliser timeframe graphique", Order = 2, GroupName = "Paramètres")]
        public bool UseChartTimeframe { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Type timeframe calibration", Order = 3, GroupName = "Paramètres")]
        public BarsPeriodType CalibrationPeriodType { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Valeur timeframe calibration", Order = 4, GroupName = "Paramètres")]
        [Range(1, int.MaxValue)]
        public int CalibrationPeriodValue { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Longueur fenêtre N", Order = 5, GroupName = "Paramètres")]
        [Range(2, int.MaxValue)]
        public int CalibrationLength { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Seuil |z| outlier", Order = 6, GroupName = "Paramètres")]
        [Range(0, double.MaxValue)]
        public double OutlierZ { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Geler coefficients", Order = 7, GroupName = "Paramètres")]
        public bool FreezeCoefficients { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Utiliser coefficients manuels", Order = 8, GroupName = "Paramètres")]
        public bool UseManualCoefficients { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "α manuel", Order = 9, GroupName = "Paramètres")]
        public double AlphaManual { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "β manuel", Order = 10, GroupName = "Paramètres")]
        public double BetaManual { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Niveaux GLD (label@valeur)", Order = 11, GroupName = "Paramètres")]
        public string LevelsGldCsv { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Niveaux GC pour conversion inverse", Order = 12, GroupName = "Paramètres")]
        public string LevelsGcCsv { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Arrondi tick GC", Order = 13, GroupName = "Paramètres")]
        [Range(0, double.MaxValue)]
        public double RoundToTick { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Tracer GLD spot converti", Order = 14, GroupName = "Paramètres")]
        public bool ShowSpotConverted { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Tracer conversion inverse", Order = 15, GroupName = "Paramètres")]
        public bool PlotInverse { get; set; }

        #endregion
    }
}
