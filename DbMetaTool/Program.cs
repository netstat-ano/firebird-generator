using System;
using System.Data;
using System.IO;
using FirebirdSql.Data.FirebirdClient;
namespace DbMetaTool
{
    public static class Program
    {
        //Zmienne sa potrzebne do zbudowania bazy danych (nie chcialem zmieniac sygnatur metod)
        private static readonly string DB_USER = "SYSDBA";
        private static readonly string DB_PASSWORD = "password";

        // Przykładowe wywołania:
        // DbMetaTool build-db --db-dir "C:\db\fb5" --scripts-dir "C:\scripts"
        // DbMetaTool export-scripts --connection-string "..." --output-dir "C:\out"
        // DbMetaTool update-db --connection-string "..." --scripts-dir "C:\scripts"
        public static int Main(string[] args)
        {
            if (args.Length == 0)
            {
                Console.WriteLine("Użycie:");
                Console.WriteLine("  build-db --db-dir <ścieżka> --scripts-dir <ścieżka>");
                Console.WriteLine("  export-scripts --connection-string <connStr> --output-dir <ścieżka>");
                Console.WriteLine("  update-db --connection-string <connStr> --scripts-dir <ścieżka>");
                return 1;
            }

            try
            {
                var command = args[0].ToLowerInvariant();

                switch (command)
                {
                    case "build-db":
                        {
                            string dbDir = GetArgValue(args, "--db-dir");
                            string scriptsDir = GetArgValue(args, "--scripts-dir");

                            BuildDatabase(dbDir, scriptsDir);
                            Console.WriteLine("Baza danych została zbudowana pomyślnie.");
                            return 0;
                        }

                    case "export-scripts":
                        {
                            string connStr = GetArgValue(args, "--connection-string");
                            string outputDir = GetArgValue(args, "--output-dir");

                            ExportScripts(connStr, outputDir);
                            Console.WriteLine("Skrypty zostały wyeksportowane pomyślnie.");
                            return 0;
                        }

                    case "update-db":
                        {
                            string connStr = GetArgValue(args, "--connection-string");
                            string scriptsDir = GetArgValue(args, "--scripts-dir");

                            UpdateDatabase(connStr, scriptsDir);
                            Console.WriteLine("Baza danych została zaktualizowana pomyślnie.");
                            return 0;
                        }

                    default:
                        Console.WriteLine($"Nieznane polecenie: {command}");
                        return 1;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Błąd: " + ex.Message);
                return -1;
            }
        }

        private static string GetArgValue(string[] args, string name)
        {
            int idx = Array.IndexOf(args, name);
            if (idx == -1 || idx + 1 >= args.Length)
                throw new ArgumentException($"Brak wymaganego parametru {name}");
            return args[idx + 1];
        }

        /// <summary>
        /// Buduje nową bazę danych Firebird 5.0 na podstawie skryptów.
        /// </summary>
        public static void BuildDatabase(string databaseDirectory, string scriptsDirectory)
        {
            if (!Directory.Exists(databaseDirectory))
                Directory.CreateDirectory(databaseDirectory);

            // Tworzymy nazwę bazy dynamicznie na podstawie katalogu
            string dbName = Path.GetFileName(databaseDirectory.TrimEnd(Path.DirectorySeparatorChar)) + ".fdb";
            string dbPath = Path.Combine(databaseDirectory, dbName);

       

                if (File.Exists(dbPath))
                {
                    throw new Exception("Baza danych juz istnieje");
                }

                var connectionString = $"User={DB_USER};Password={DB_PASSWORD};Database={dbPath};DataSource=localhost;Port=3050;";
                FbConnection.CreateDatabase(connectionString);
                Console.WriteLine($"Baza danych utworzona: {dbPath}");

                using var connection = new FbConnection(connectionString);
                connection.Open();

                string[] categories = { "domain", "table", "proc" };

                foreach (var category in categories)
                {
                    var files = Directory.GetFiles(scriptsDirectory, $"{category}_*.sql");
                    foreach (var file in files)
                    {
                        try
                        {
                            string script = File.ReadAllText(file);
                            using var cmd = new FbCommand(script, connection);
                            cmd.ExecuteNonQuery();
                            Console.WriteLine($"Wykonano skrypt [{category}]: {Path.GetFileName(file)}");
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"Błąd przy wykonywaniu {Path.GetFileName(file)}: {ex.Message}");
                        }
                    }
                }

                Console.WriteLine("Budowanie bazy danych zakończone.");
            
        }

        /// <summary>
        /// Generuje skrypty metadanych z istniejącej bazy danych Firebird 5.0.
        /// </summary>
        public static void ExportScripts(string connectionString, string outputDirectory)
        {
            if (!Directory.Exists(outputDirectory))
                Directory.CreateDirectory(outputDirectory);

            using var connection = new FbConnection(connectionString);
            connection.Open();

            // Domeny
            using var domainCmd = new FbCommand(@"
        SELECT RDB$FIELD_NAME, RDB$FIELD_TYPE, RDB$FIELD_LENGTH, RDB$FIELD_SCALE, RDB$NULL_FLAG
        FROM RDB$FIELDS
        WHERE RDB$SYSTEM_FLAG = 0
        ORDER BY RDB$FIELD_NAME", connection);

            using var domainReader = domainCmd.ExecuteReader();
            while (domainReader.Read())
            {
                string domainName = domainReader["RDB$FIELD_NAME"].ToString().Trim();
                short fieldType = Convert.ToInt16(domainReader["RDB$FIELD_TYPE"]);
                short fieldLength = Convert.ToInt16(domainReader["RDB$FIELD_LENGTH"]);
                short fieldScale = domainReader["RDB$FIELD_SCALE"] != DBNull.Value ? Convert.ToInt16(domainReader["RDB$FIELD_SCALE"]) : (short)0;
                bool notNull = domainReader["RDB$NULL_FLAG"] != DBNull.Value && Convert.ToInt16(domainReader["RDB$NULL_FLAG"]) == 1;

                string sqlType = fieldType switch
                {
                    7 => "SMALLINT",
                    8 => "INTEGER",
                    10 => "FLOAT",
                    12 => "DATE",
                    13 => "TIME",
                    14 => $"CHAR({fieldLength})",
                    16 => "BIGINT",
                    37 => $"VARCHAR({fieldLength})",
                    _ => "UNKNOWN"
                };

                if ((fieldType == 7 || fieldType == 8 || fieldType == 16) && fieldScale < 0)
                    sqlType = $"NUMERIC({fieldLength},{-fieldScale})";

                string nullable = notNull ? " NOT NULL" : "";

                string domainFile = Path.Combine(outputDirectory, "domain_" + domainName + ".sql");
                using var writer = new StreamWriter(domainFile);
                writer.WriteLine($"-- Domain: {domainName}");
                writer.WriteLine($"CREATE DOMAIN {domainName} AS {sqlType}{nullable};");
            }





            // Tabele
            var tables = connection.GetSchema("Tables");

            foreach (DataRow table in tables.Rows)
            {
                string tableName = table["TABLE_NAME"].ToString();
                string tableFile = Path.Combine(outputDirectory, "table_" + tableName + ".sql");

                using var writer = new StreamWriter(tableFile);
                writer.WriteLine($"-- Table: {tableName}");
                writer.WriteLine($"CREATE TABLE {tableName} (");

                var columns = connection.GetSchema("Columns", new string[] { null, null, tableName });

                for (int i = 0; i < columns.Rows.Count; i++)
                {
                    var col = columns.Rows[i];

                    string colName = col["COLUMN_NAME"].ToString();
                    string colType = col["COLUMN_DATA_TYPE"].ToString();
                    string nullable = (col["IS_NULLABLE"].ToString() == "1") ? "" : " NOT NULL";

                    string dataType = colType;
                    if (colType.Equals("VARCHAR", StringComparison.OrdinalIgnoreCase) ||
                        colType.Equals("CHAR", StringComparison.OrdinalIgnoreCase))
                    {
                        dataType += $"({col["COLUMN_SIZE"]})";
                    }
                    else if (colType.Equals("DECIMAL", StringComparison.OrdinalIgnoreCase) ||
                             colType.Equals("NUMERIC", StringComparison.OrdinalIgnoreCase))
                    {
                        dataType += $"({col["NUMERIC_PRECISION"]},{col["NUMERIC_SCALE"]})";
                    }

                    string comma = (i < columns.Rows.Count - 1) ? "," : "";
                    writer.WriteLine($"  {colName} {dataType}{nullable}{comma}");
                }

                writer.WriteLine(");");
            }

            // Procedury
            using var procCmd = new FbCommand(@"
        SELECT 
            p.RDB$PROCEDURE_NAME,
            p.RDB$PROCEDURE_SOURCE,
            r.RDB$PARAMETER_NAME,
            r.RDB$PARAMETER_TYPE,
            f.RDB$FIELD_TYPE,
            f.RDB$FIELD_LENGTH
        FROM RDB$PROCEDURES p
        LEFT JOIN RDB$PROCEDURE_PARAMETERS r
            ON p.RDB$PROCEDURE_NAME = r.RDB$PROCEDURE_NAME
        LEFT JOIN RDB$FIELDS f
            ON r.RDB$FIELD_SOURCE = f.RDB$FIELD_NAME
        WHERE p.RDB$SYSTEM_FLAG = 0
        ORDER BY p.RDB$PROCEDURE_NAME, r.RDB$PARAMETER_TYPE, r.RDB$PARAMETER_NUMBER", connection);

            using var reader = procCmd.ExecuteReader();

            var procedures = new Dictionary<string, List<string>>();
            var sources = new Dictionary<string, string>();

            while (reader.Read())
            {
                string procName = reader["RDB$PROCEDURE_NAME"].ToString().Trim();
                string procSource = reader["RDB$PROCEDURE_SOURCE"].ToString();
                sources[procName] = procSource;

                if (reader["RDB$PARAMETER_NAME"] != DBNull.Value)
                {
                    string paramName = reader["RDB$PARAMETER_NAME"].ToString().Trim();
                    short fieldType = Convert.ToInt16(reader["RDB$FIELD_TYPE"]);
                    short fieldLength = Convert.ToInt16(reader["RDB$FIELD_LENGTH"]);

                    string sqlType = fieldType switch
                    {
                        7 => "SMALLINT",
                        8 => "INTEGER",
                        10 => "FLOAT",
                        12 => "DATE",
                        13 => "TIME",
                        14 => $"CHAR({fieldLength})",
                        16 => "BIGINT",
                        37 => $"VARCHAR({fieldLength})",
                        _ => "UNKNOWN"
                    };

                    if (!procedures.ContainsKey(procName))
                        procedures[procName] = new List<string>();

                    procedures[procName].Add($"{paramName} {sqlType}");
                }
            }

            foreach (var procName in sources.Keys)
            {
                string paramList = procedures.ContainsKey(procName)
                    ? "(" + string.Join(", ", procedures[procName]) + ")"
                    : "";

                string body = string.Join("\n", sources[procName]
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => "    " + l.Trim()));

                string procFile = Path.Combine(outputDirectory, "proc_" + procName + ".sql");

                using var writer = new StreamWriter(procFile);
                writer.WriteLine($"-- Procedure: {procName}");
                writer.WriteLine($"CREATE OR ALTER PROCEDURE {procName} {paramList} AS");
                writer.WriteLine(body + ";");
            }

            Console.WriteLine("Export zakończony.");
        }


        /// <summary>
        /// Aktualizuje istniejącą bazę danych Firebird 5.0 na podstawie skryptów.
        /// </summary>
        public static void UpdateDatabase(string connectionString, string scriptsDirectory)
        {
            if (!Directory.Exists(scriptsDirectory))
            {
                Console.WriteLine($"Katalog ze skryptami nie istnieje: {scriptsDirectory}");
                return;
            }

                using var connection = new FbConnection(connectionString);
                connection.Open();
                Console.WriteLine("Połączono z bazą danych.");

                string[] categories = { "domain", "table", "proc" };

                foreach (var category in categories)
                {
                    var files = Directory.GetFiles(scriptsDirectory, $"{category}_*.sql");
                    foreach (var file in files)
                    {
                        using var transaction = connection.BeginTransaction();
                        try
                        {
                            string script = File.ReadAllText(file);
                            using var cmd = new FbCommand(script, connection, transaction);
                            cmd.ExecuteNonQuery();
                            transaction.Commit();
                            Console.WriteLine($"Wykonano skrypt [{category}]: {Path.GetFileName(file)}");
                        }
                        catch (Exception ex)
                        {
                            transaction.Rollback();
                            Console.WriteLine($"Błąd przy wykonywaniu {Path.GetFileName(file)}: {ex.Message}");
                        }
                    }
                }

                Console.WriteLine("Aktualizacja bazy danych zakończona.");
            }
     
        }
    }
