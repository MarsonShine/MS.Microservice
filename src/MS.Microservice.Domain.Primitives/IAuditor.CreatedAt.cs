using System;

namespace MS.Microservice.Core.Domain.Entity
{
    public interface ICreatedAt
    {
        DateTime CreatedAt
        {
            get; set;
        }
    }
}
