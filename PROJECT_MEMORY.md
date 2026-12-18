# Memoria del proyecto (Condo-PY-BACK / Expenses)

Conocimiento acumulado, no historial. Fuente de verdad: decisión confirmada por Tony > código verificado > `docs/` > esta memoria. Última revisión: 2026-11-11 (rama `feature/pagos-online`).

## A. Identidad
- Plataforma de administración de edificios/condominios para Paraguay (nombre comercial Expenses, dominio `expenses.com.py`; antes CondoPY y `tramiya.com.py`).
- Usuarios: empresas administradoras y sus operadores, encargados de edificio, propietarios, residentes y porteros; SuperAdmin administra la plataforma y sus módulos de pago (según las notas de Tony; el cobro como servicio es de él).
- Tres repos separados: BACK (este), `../Condo-PY-WEB` (Angular) y `../CondoPY-APP` (Ionic/Android). El APK se publica en el sitio y el backend avisa por push cuando hay uno nuevo.

## B. Decisiones establecidas
- Pagos: del cargo más antiguo al más nuevo; el comprobante (unidad + periodo, con mora) se paga completo; sin parciales ni saldo a favor (desde 2026-09-21).
- Facturación (2026-12-11, solo PY y periodos nuevos): publicar la liquidación emite una factura válida por unidad con el timbrado activo (sin borrador ni comprobante); lotes de 20 por `PeriodPublicationWorker`, periodo en `Issuing` hasta terminar; la factura es la unidad de pago; la mora se factura aparte y a mano (`POST invoices/late-fee`); `InvoiceDraftService` eliminado. Anular (`POST invoices/{id}/void`, 2026-12-14): una transacción deja la anulada + sucesora en **borrador** (se emite a mano) y avisa una vez (`InvoiceVoided`, con el motivo) a propietarios y residentes vigentes de la unidad; el PDF de anulada lo baja también el propietario. Estados (2026-12-14): Borrador solo nace al anular (`POST invoices/draft` cerrado, 409); despublicar un período sin pagos deja sus facturas en `Reverted` (no `Voided`) y devuelve los números al timbrado si son la cola (`ReleaseNumbersAsync`); las facturas no se eliminan (guarda en `PrepareChangesForSave` + triggers `InvoiceProtection`); despublicar con pagos sigue bloqueado (caso futuro). Migraciones `20261211182625_InvoiceFromSettlement` y `20261214190704_InvoiceImmutability`: Notas de crédito (2026-12-14): no se eliminan (guarda + triggers `CreditNoteProtection`), ciclo Borrador → Aprobada|Rechazada, Aprobada → Anulada; con NC aprobada se bloquea anular la factura o despublicar el período (409), las NC en borrador pasan a Rechazadas solas; adjuntos solo se quitan en borrador; aprobar y anular avisan a propietarios y residentes (`CreditNoteApproved`/`CreditNoteVoided`, abre la factura). Migraciones `InvoiceImmutability` y `CreditNoteImmutability`: `.sql` pendientes de aplicar en el VPS, en ese orden y con `-I -b`.
- Cargos solo desde la liquidación del periodo; un cargo individual de unidad es un crédito a recuperar (cuenta 1.3.06), no un resultado (2026-10-21).
- Liquidación: Operador carga, BuildingManager aprueba, CompanyAdmin publica; en AR existe la cadena sin presidente (`ManagerAdmin`).
- Pagos online: el dinero no pasa por la plataforma (comercio propio de cada cliente); proveedor agnóstico; titular del comercio obligatorio para activar; si el importe cambia entre cobro y confirmación, queda `ReviewRequired` y se devuelve el dinero; edificios de prueba (`IsTest`) para el simulador. Comisión: sin definir, campos nulos hasta hablar con el contador (decisiones D-1 a D-7, 2026-10-20).
- Libro Diario: uno por edificio, titular configurable (consorcio o administradora); se asienta con botón por periodo, correcciones por contraasiento (D1-D3, `docs/PLAN_ALINEACION_ASIENTOS_CONTABLES_PY.md`).
- Marketplace: solo dentro del mismo edificio, comisión configurable por SuperAdmin y congelada en la reserva, ganancia como saldo a favor del propietario principal (`docs/ESPECIFICACION_MARKETPLACE.md`).
- Configuración de Finanzas, de módulos y de pagos online (Bancard, `api/payment-connections` y sección «Pagos online» del Centro) solo la maneja SuperAdmin; ningún otro rol la ve (2026-12-14); el plan de cuentas genérico se importa y admite Excel del cliente.
- Multipaís: PY es el estándar; AR operativo con lo legal sin validar por abogado/contador; VE es borrador. AR y VE no emiten facturas ni cobran online (`capability_disabled`).
- Bancard (reglamento, según notas de Tony): sin recargo al cliente por pagar con tarjeta, contracargos hasta 12 meses y reversa solo el mismo día a la misma tarjeta; comercio propio vs marketplace es una decisión de negocio aún abierta.
- Votaciones (2026-11-11): dos canales (propietario desde su cuenta + personal carga asamblea presencial); informativa por defecto en TODOS los países (también PY) hasta validación legal; gestionan Encargado/CompanyAdmin/SuperAdmin, el Operador solo carga votos.
- Comandos de voz (2026-11-12): intérprete por reglas propias en el BACK (sin IA ni servicio externo); lo que escribe siempre pide confirmación; antigüedad de morosos = «al menos N» por calendario sobre el comprobante impago más viejo; edificio = el elegido en pantalla.
- Empresas, condominios, edificios y unidades: solo el equipo de Expenses (SuperAdmin) los crea, modifica y elimina; los roles de la empresa los consultan (2026-12-18). Quedan como estaban: secciones de mora y fondos del Centro de configuración, calibración de la liquidación y exoneración de mora por unidad.
- Rechazado: pagos parciales, interés compuesto, segundo vencimiento y bloqueo por mora (fuera de alcance, Fase 0 multipaís; también para votar).

## C. Estado actual (verificar contra el código antes de confiar)
- En `main` (hasta 2026-10-20): finanzas, centro de configuración, marketplace, NC de proveedor, conciliación.
- Solo en `feature/pagos-online` (27 commits por delante de `main`, sin merge): pagos online Etapa 1 con simulador (`FakePaymentProvider`), publicidad por edificio (`AdCampaign`), núcleo multipaís, cargo individual, QR de verificación de la liquidación (`DocumentVerification`).
- Pagos online: la configuración Bancard y el cobro con proveedor falso existen; el adaptador real de Bancard NO existe. Dependencia: respuestas de Bancard (cruce del callback por `link_alias`, reversa solo el mismo día) y la definición de comisión.
- QR de liquidación: hecha la opción A (verificar); pendientes B (ver mi cuenta), C (pagar, depende de pagos online), interruptor por edificio y otros documentos.
- Asientos: libro persistido con correlativo (`JournalEntry`, `JournalSequence`) y bloqueo por triggers; el devengado (D4) sigue sin definir y se arranca en caja. Auditoría 2026-11-12 (sin commit): la vista previa avisa gastos que el libro no toma (`Excluded`) y correcciones en mes cerrado (se permiten, solo aviso); `FinanceSettings.RowVersion` evita que dos asentados se pisen (migración `FinanceSettingsRowVersion`, aplicada en VPS 2026-11-12); `OwnerPayments.Reference` es única por empresa.
- Publicidad: interruptor `AdsEnabled` por edificio hecho en BACK/WEB; falta que la APP la consuma.
- Votaciones: Fase 1 (integridad) hecha 2026-11-11 en BACK/WEB sin commit (`VoteService`, `VoteTally`, historial `VoteCastEvents` de solo inserción, resultado congelado con hash al cerrar, anulación con motivo, RowVersion; migración `VotingIntegrity` aplicada en VPS 2026-11-12; guía `docs/GUIA_PRUEBAS_VOTACIONES.md`). Pendientes: Fase 2 (cierre automático, aviso de cierre, acta PDF con QR, voto secreto) y Fase 3 (canal del propietario `api/me/votes` + APP, cuando Tony diga).
- Comandos de voz: hechos y commiteados 2026-11-12 (BACK 6a9300a, WEB 8671666, APP 22c0cea sin push) (`VoiceCommandParser`, `GET api/voice-commands/interpret`, `GET api/morosity/units`; WEB botón en la barra; APP `/manager/voice` con plugin `@capacitor-community/speech-recognition` 7.0.1, falta compilar el APK). Sin migración. Guía `docs/GUIA_PRUEBAS_COMANDOS_DE_VOZ.md`.
- Centro de configuración: BACK fases 1-7 y WEB hechos; falta la APP y la fase 8 (según `docs/ESPECIFICACION_CENTRO_CONFIGURACION.md`).
- Pendiente de decisión de Tony: devengado (D4), comisión de pagos online, alcance de QR B/C.
- APP: el lado móvil de pagos online, publicidad y varias pantallas del Encargado depende de que Tony lo pida; web y app se prueban por Tony, no por el agente.

## D. Restricciones críticas
- Sin filtro global de EF: todo acceso filtra por empresa/edificio a mano (hubo auditoría de aislamiento 2026-09-29 con hallazgos abiertos; ver `docs/` y preguntar antes de asumir que están corregidos).
- Migración nueva = migración EF + `.sql` idempotente; en el VPS se aplica a mano antes del código.
- El Libro Diario no se modifica ni se borra; errores por contraasiento.
- Estructura de `Company` y moneda/impuesto salen del perfil de país; no hardcodear guaraníes ni IVA 10/5 en lógica común.

- Las claves de comercios de pago viven cifradas en base; la clave maestra (`Payments__MasterKey`) va solo en el servidor: perderla deja las conexiones inservibles.

## E. Problemas conocidos
- `docs/PLAN_ALINEACION_ASIENTOS_CONTABLES_PY.md` dice «nada implementado», pero el código ya tiene asientos persistidos: el doc está desactualizado (verificar qué fases quedan).
- 2026-11-12 se aplicaron en el VPS (sqlcmd -I -b, todas OK) las 9 migraciones `.sql` de `feature/pagos-online` que no están en `main` (de `OnlinePaymentIntents` a `FinanceSettingsRowVersion`). Las posteriores no tienen constancia: verificar en `__EFMigrationsHistory`.
- 93 pruebas se omiten sin `CONDO_TEST_SQLSERVER` (cifra de `docs/ESTADO_CIERRE_NUCLEO_MULTIPAIS.md`, 2026-11-02); SQLite no suma decimales como SQL Server.
- `appsettings.json` versionado contiene una clave JWT: no copiarla; conviene rotarla si es la de producción (sin confirmar).

## F. Lecciones
- Tony prueba la UI él mismo: el agente compila, corre pruebas del área y deja el trabajo para su revisión.
- Aplicar `.sql` sin `-I` registra el historial sin aplicar el cambio (pasó 2026-09-21): verificar que la columna/tabla exista tras migrar.
- Una migración y su código van en orden: primero esquema, luego despliegue del backend.
- Los docs de `docs/` pueden quedar atrás del código; ante diferencia, manda el código y se pregunta a Tony si la decisión cambió.
- Nunca copiar contraseñas, claves ni tokens de notas, configuración o logs a archivos del repo.
