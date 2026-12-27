using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace IBK.Bots.Core.Data.Conventions;

/// <summary>
/// snake_case for every database identifier (DB_SCHEMA conventions): tables, columns, primary and foreign keys, indexes and
/// check constraints — <c>BotModule.TgBotId</c> becomes <c>bot_modules.tg_bot_id</c>, <c>PK_bots</c> becomes <c>pk_bots</c>.
/// Runs when the model is finalised, after every entity configuration, so explicit names are normalised the same way
/// (an already snake_case name is left as it is). Replaces the EFCore.NamingConventions package (plan/04 §4, AGENT_GUIDE §4).
/// </summary>
public sealed class SnakeCaseNamingConvention : IModelFinalizingConvention
{
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        foreach (IConventionEntityType entityType in modelBuilder.Metadata.GetEntityTypes())
        {
            if (entityType.GetTableName() is { } tableName)
            {
                entityType.SetTableName(ToSnakeCase(tableName));
            }

            foreach (IConventionProperty property in entityType.GetProperties())
            {
                property.SetColumnName(ToSnakeCase(property.GetColumnName()));
            }

            foreach (IConventionKey key in entityType.GetKeys())
            {
                if (key.GetName() is { } keyName)
                {
                    key.SetName(ToSnakeCase(keyName));
                }
            }

            foreach (IConventionForeignKey foreignKey in entityType.GetForeignKeys())
            {
                if (foreignKey.GetConstraintName() is { } constraintName)
                {
                    foreignKey.SetConstraintName(ToSnakeCase(constraintName));
                }
            }

            foreach (IConventionIndex index in entityType.GetIndexes())
            {
                if (index.GetDatabaseName() is { } indexName)
                {
                    index.SetDatabaseName(ToSnakeCase(indexName));
                }
            }

            foreach (IConventionCheckConstraint checkConstraint in entityType.GetCheckConstraints())
            {
                if (checkConstraint.Name is { } name)
                {
                    checkConstraint.SetName(ToSnakeCase(name));
                }
            }
        }
    }

    /// <summary>
    /// <c>TgBotId</c> → <c>tg_bot_id</c>, <c>HTMLParser</c> → <c>html_parser</c>, <c>PK_bots</c> → <c>pk_bots</c>;
    /// an identifier that is already snake_case is returned unchanged.
    /// </summary>
    public static string ToSnakeCase(string identifier)
    {
        ArgumentNullException.ThrowIfNull(identifier);

        StringBuilder builder = new(identifier.Length + 8);
        for (int i = 0; i < identifier.Length; i++)
        {
            char current = identifier[i];
            if (char.IsUpper(current))
            {
                bool previousIsLowerOrDigit = i > 0 && (char.IsLower(identifier[i - 1]) || char.IsDigit(identifier[i - 1]));
                bool startsNewWordInAcronym = i > 0 && i + 1 < identifier.Length && char.IsUpper(identifier[i - 1]) && char.IsLower(identifier[i + 1]);
                if (previousIsLowerOrDigit || startsNewWordInAcronym)
                {
                    builder.Append('_');
                }

                builder.Append(char.ToLowerInvariant(current));
            }
            else
            {
                builder.Append(current);
            }
        }

        return builder.ToString();
    }
}
