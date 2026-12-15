# ProgressOnderwijsUtils.Metrics

Progress Onderwijs Utils Metrics - An in-process metrics collector.

It listens to the `http.server.request.duration` and `http.server.active_requests` instruments of ASP.NET Core and the
`db.client.operation.duration` instrument of the OpenTelemetry SqlClient instrumentation, and samples the thread pool
and the SqlClient connection pools. Everything is kept per second in lock-free ring buffers, from which a window of
seconds can be collected at any time.

The application supplies the dimensions (which database and which endpoint a measurement belongs to) and decides what
to do with a collection; this package contains no persistence. To recognise the database of a measurement, read the
`db.namespace` tag with `SqlClientDbNamespace.Classify`: for a named SQL Server instance that tag is
`{instance}.{database}` rather than just the database.

Register it at startup with `services.AddProgressOnderwijsMetrics(collector, samplingFailed)`: this enables the
OpenTelemetry SqlClient instrumentation and starts the collector before the web server accepts its first request.

From 120.10.0 on (the version after 1.1.0), this package is released together with ProgressOnderwijsUtils and has the
same version, so that it always depends on the ProgressOnderwijsUtils it was built against. Reference both packages
with the same version.
