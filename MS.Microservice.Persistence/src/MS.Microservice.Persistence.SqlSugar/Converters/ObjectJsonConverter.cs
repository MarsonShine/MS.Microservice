using MS.Microservice.Core.Serialization;
using SqlSugar;
using System;
using System.Data;

namespace MS.Microservice.Persistence.SqlSugar.Converters
{
    public class ObjectJsonConverter : ISugarDataConverter
    {
        private static readonly SqlSugarSerializeService SerializeService = new(DefaultSerializeSetting.Default);

        public SugarParameter ParameterConverter<T>(object columnValue, int columnIndex)
        {
            if (columnValue == null)
            {
                return new SugarParameter("@" + columnIndex, null);
            }

            var value = SerializeService.SerializeObject(columnValue);
            return new SugarParameter("@" + columnIndex, value);
        }

        public T QueryConverter<T>(IDataRecord dataRecord, int dataRecordIndex)
        {
            var value = dataRecord.GetValue(dataRecordIndex);
            if (value == DBNull.Value)
            {
                return default!;
            }

            return SerializeService.DeserializeObject<T>(value.ToString()!);
        }
    }
}
