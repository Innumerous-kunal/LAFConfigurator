using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace LAFConfigurator.Converters
{
    /// <summary>
    /// Produces a rounded-rectangle clip the size of the element it is bound to. A Border's
    /// CornerRadius does not clip its child, so a DataGrid inside a rounded card still paints
    /// square corners; clipping the card with this converter rounds the grid with it.
    ///
    /// Bind ActualWidth and ActualHeight of the element, and pass the corner radius as the
    /// ConverterParameter.
    /// </summary>
    public class RoundedClipConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values == null || values.Length < 2)
                return null;

            double width  = ToDouble(values[0]);
            double height = ToDouble(values[1]);

            if (width <= 0 || height <= 0)
                return null;

            double radius = ToDouble(parameter);

            if (radius <= 0)
                radius = 10;

            return new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }

        private static double ToDouble(object value)
        {
            if (value is double)
                return (double)value;

            double parsed;

            return double.TryParse(System.Convert.ToString(value, CultureInfo.InvariantCulture),
                                   NumberStyles.Any, CultureInfo.InvariantCulture, out parsed)
                ? parsed
                : 0;
        }
    }
}
