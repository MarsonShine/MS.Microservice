using static MS.Microservice.Core.Functional.PhoneNumber;

namespace MS.Microservice.Core.Functional
{
    using static F;
    public readonly record struct CountryCode
    {
        private readonly string _value;

        public CountryCode(string value)
        {
            _value = value ?? throw new ArgumentNullException(nameof(value));
        }

        public static implicit operator string(CountryCode cc) => cc._value;
        public static implicit operator CountryCode(string s) => new(s);

        public override string ToString() => _value;
    }

    public record PhoneNumber(NumberType Type, CountryCode CountryCode, Number Nr)
    {
        public static Func<NumberType, CountryCode, Number, PhoneNumber> Create
            = (type, countryCode, nr) => new PhoneNumber(type, countryCode, nr);
        public override string ToString()
            => $"{Type}: +{CountryCode} {Nr}";

        public enum NumberType
        {
            Mobile, Home, Office
        }

        /// <summary>National digits, without the country code. Leading zeros are significant.</summary>
        public struct Number
        {
            private readonly string? _digits;

            public Number(string digits) => _digits = digits ?? throw new ArgumentNullException(nameof(digits));

            public override readonly string ToString() => _digits ?? string.Empty;
        }

        public static Func<CountryCode, Validation<CountryCode>> ValidCountryCode = countryCode =>
            countryCode.ToString() switch
            {
                "uk" => Valid(countryCode),
                "us" => Valid(countryCode),
                _ => Invalid(new Error("0", $"Unsupported country code: {countryCode}"))
            };

        public static Func<Number, Validation<Number>> ValidNumber = number =>
        {
            var digits = number.ToString();
            return digits.Length > 0 && digits.All(char.IsAsciiDigit)
                ? Valid(number)
                : Invalid(new Error("0", "A phone number must contain only ASCII digits and cannot be empty."));
        };

        public static Func<NumberType, Validation<NumberType>> ValidNumberType = numberType =>
            numberType switch
            {
                NumberType.Mobile => Valid(numberType),
                NumberType.Home => Valid(numberType),
                NumberType.Office => Valid(numberType),
                _ => Invalid(new Error("0", $"Unsupported number type: {numberType}"))
            };

        public static Validation<PhoneNumber> CreatePhoneNumber(NumberType type, CountryCode countryCode, Number number) => Valid(Create)
            .Apply(ValidNumberType(type))
            .Apply(ValidCountryCode(countryCode))
            .Apply(ValidNumber(number));
    }

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static class Demo
    {
        /// <summary>Legacy demo entry point. Output is opt-in.</summary>
        public static void Run() => Run(TextWriter.Null);

        public static void Run(TextWriter output)
        {
            ArgumentNullException.ThrowIfNull(output);
            var mod5 = F.ApplyR<int, int, int>(F.Remainder, 5);
            output.WriteLine(mod5(13));
            output.WriteLine(mod5(-13));
            output.WriteLine(PhoneNumber.Create(NumberType.Mobile, "uk", new Number("07700900000")));
        }
    }
}
