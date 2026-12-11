namespace Condo.Domain.Enums;

public enum ExpensePeriodStatus
{
    Draft = 1,
    Closed = 2,
    Published = 3,
    // Publicacion en curso: se estan emitiendo las facturas de las unidades. Los propietarios todavia no ven el periodo.
    Issuing = 4
}
