using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping.CodeLists;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping;

/// <summary>
/// Reads a mapping definition from YAML and checks it (spec FR-06): the YAML itself, its schema
/// (<c>Mapping/Schema/mapping-definition.schema.json</c>), and what no schema can see: that a target table and column exist, that a
/// function or quality rule is registered and accepts its arguments, and that names inside the file point at something.
/// </summary>
/// <remarks>
/// A definition with one error does not load, and every error is reported with its line, so an author mends a file in one go. Whatever the
/// text, the outcome is a <see cref="MappingLoadResult"/>, never an exception. Nothing is logged here (ADR-015).
/// </remarks>
public sealed class MappingDefinitionLoader(TableDescriptorRegistry tables, TransformFunctionRegistry functions, QualityRuleRegistry qualityRules)
{
    private static readonly MarkedSchema Schema = new(
        "mapping-definition.schema.json", "A code list has exactly one of 'default' and 'unmapped: reject'.");

    private const string UseTheUsersMap = "The section 'users' says who a source user is, and the function 'user_ref' fills the person's column.";

    /// <summary>Reads and checks the definition <paramref name="yaml"/>.</summary>
    public MappingLoadResult Load(string yaml)
    {
        ArgumentNullException.ThrowIfNull(yaml);

        var errors = new List<MappingLoadError>();
        MappingDefinition? definition = null;
        if (MarkedYaml.Read(yaml, errors) is { } root)
        {
            errors.AddRange(Schema.Check(root));
            definition = new Reading(tables, functions, qualityRules, errors).Definition(root.Get("mapping"));
        }

        return errors.Count == 0
            ? new(definition, [])
            : new(null, [.. errors.Distinct().OrderBy(error => error.Line).ThenBy(error => error.Reason, StringComparer.Ordinal)]);
    }

    /// <summary>
    /// One reading of one file. It goes past what the schema has already refused: a gap or a node of the wrong shape reads as nothing,
    /// and the definition built from it is thrown away.
    /// </summary>
    private sealed class Reading(
        TableDescriptorRegistry tables, TransformFunctionRegistry functions, QualityRuleRegistry qualityRules, List<MappingLoadError> errors)
    {
        public MappingDefinition Definition(MarkedNode node)
        {
            var codeLists = node.Get("codeLists").MembersOrNone.ToDictionary(list => list.Key, list => List(list.Key, list.Value), StringComparer.Ordinal);
            var hasUsers = !node.Get("users").IsMissing;
            var entities = node.Get("entities").MembersOrNone
                .ToDictionary(member => member.Key, member => Entity(member.Key, member.Value, codeLists, hasUsers), StringComparer.Ordinal);
            CheckOrder(node.Get("entities"), entities);

            return new MappingDefinition
            {
                Name = Text(node.Get("name")),
                Description = node.Get("description").Text,
                Source = Source(node.Get("source")),
                Entities = [.. entities.Values.OrderBy(entity => entity.Order).ThenBy(entity => entity.Name, StringComparer.Ordinal)],
                Relationships = [.. node.Get("relationships").MembersOrNone
                    .SelectMany(child => Relationships(child.Key, child.Value, entities))
                    .OrderBy(relationship => relationship.Entity, StringComparer.Ordinal).ThenBy(relationship => relationship.Lookup, StringComparer.Ordinal)],
                CodeLists = codeLists,
                Users = node.Get("users") is { IsMissing: false } users ? Users(users, entities) : null,
                QualityRules = node.Get("qualityRules").MembersOrNone
                    .ToDictionary(member => member.Key, member => Quality(member.Key, member.Value, entities, node.Get("relationships")), StringComparer.Ordinal),
                Automations = node.Get("automations") is { IsMissing: false } automations ? Automations(automations) : AutomationDispositions.None,
            };
        }

        private AutomationDispositions Automations(MarkedNode node)
        {
            var items = new Dictionary<Guid, AutomationDisposition>();
            foreach (var (id, item) in node.Get("items").MembersOrNone)
            {
                var disposition = Automation(item);
                if (Guid.TryParseExact(id, "D", out var known)) // the schema has refused any other
                {
                    items[known] = disposition;
                }
            }

            return new(node.Get("cloudFlows").Text == "suppressed", items);
        }

        private AutomationDisposition Automation(MarkedNode node)
        {
            var isDeferred = Text(node.Get("disposition")) == "deferred";
            foreach (var name in new[] { "reason", "later", "step" }.Where(name => node.Get(name) is { IsMissing: false, Text: { } text } && string.IsNullOrWhiteSpace(text)))
            {
                Error(node.Get(name), $"'{name}' is blank.");
            }

            foreach (var name in new[] { "later", "step" }.Where(name => node.Get(name).IsMissing == isDeferred))
            {
                Error(node, isDeferred
                    ? $"A deferred automation says with 'later' what is done after the load, and with 'step' where; '{name}' is missing."
                    : $"Only a deferred automation has '{name}'.");
            }

            return new(Text(node.Get("fingerprint")), isDeferred, Text(node.Get("reason")), node.Get("later").Text, node.Get("step").Text);
        }

        private MappingSource Source(MarkedNode node)
        {
            var system = node.Get("system");
            if (system.Text is { } code && SourceKey.ValidateSourceSystem(code) is not null)
            {
                Error(system, $"The source system must be a code of lower-case letters, digits and hyphens, {SourceKey.SourceSystemMaxLength} characters at most.");
            }

            return new(Text(system), Text(node.Get("format")), node.Get("options").MembersOrNone
                .ToDictionary(option => option.Key, option => Text(option.Value), StringComparer.Ordinal));
        }

        private MappingEntity Entity(string name, MarkedNode node, Dictionary<string, CodeList> codeLists, bool hasUsers)
        {
            var table = node.Get("table");
            var descriptor = Table(table, table.IsMissing ? name : table.Text);
            var fields = new SortedDictionary<string, FieldRule>(StringComparer.Ordinal);

            foreach (var (source, target) in node.Get("columns").MembersOrNone)
            {
                Field(target, target.Text, Checked(target, new TransformRule(CopyFunction.FunctionName, [new TransformArgument(source, null)])));
            }

            foreach (var (column, rule) in node.Get("fields").MembersOrNone)
            {
                Field(rule, column, Rule(rule));
            }

            if (!fields.ContainsKey(LandingColumns.SourceId))
            {
                Error(node, $"The entity has no rule for '{LandingColumns.SourceId}', so its rows would have no key.");
            }

            return new MappingEntity
            {
                Name = name,
                Table = descriptor?.Table ?? string.Empty,
                Source = Text(node.Get("source")),
                Order = node.Get("order").Value as long? ?? 0,
                Filters = [.. node.Get("filter").MembersOrNone.OrderBy(filter => filter.Key, StringComparer.Ordinal)
                    .Select(filter => new SourceFilter(filter.Key, Compared(filter.Value.Get("in")), Compared(filter.Value.Get("notIn"))))],
                Fields = [.. fields.Values],
            };

            void Field(MarkedNode at, string? column, TransformRule? rule)
            {
                if (column is null)
                {
                    return;
                }

                if (!fields.TryAdd(column, new FieldRule(column, rule ?? new(string.Empty, []))))
                {
                    Error(at, $"The column '{column}' already has a rule in this entity.");
                }

                if (column == LandingColumns.SourceId)
                {
                    if (rule is not null && functions.Find(rule.Function) is not SourceKeyFunction)
                    {
                        Error(at, $"The column '{column}' takes the function 'source_key' only, which gives a value that works as a key.");
                    }
                }
                else if (LandingColumns.WriterOwned.Contains(column) || DontMonitorStamp.Names(column))
                {
                    Error(at, $"The column '{column}' is set by the load itself, never by a mapping.");
                }
                else if (descriptor is not null)
                {
                    Column(at, descriptor, column);
                }

                if (rule is not null && functions.Find(rule.Function) is ParentKeyFunction)
                {
                    Error(at, "The function 'parent_key' stands under 'relationships', which names the parent.");
                }

                if (rule is not null && functions.Find(rule.Function) is CodeListFunction)
                {
                    CheckCodeList(at, rule, descriptor, column, codeLists);
                }

                CheckDeferred(at, descriptor, column);
                if (rule is not null && functions.Find(rule.Function) is UserRefFunction)
                {
                    CheckUserRef(at, descriptor, column, hasUsers);
                }
                else if (rule is not null && descriptor?.ParentLookups.Any(lookup => !lookup.Reference && lookup.Column == column) == true)
                {
                    Error(at, $"The column '{column}' of the table '{descriptor.Table}' points at a record the job loads. Under 'fields' only 'user_ref' fills"
                        + " one, for a person; every other parent stands under 'relationships'.");
                }
                else if (descriptor?.ParentLookups.Any(lookup => lookup.Column == column && IsPrincipal(lookup.TargetTable)) == true)
                {
                    Error(at, $"The column '{column}' of the table '{descriptor.Table}' points at a user or a team, and no mapping fills one. {UseTheUsersMap}");
                }
            }
        }

        /// <summary>A lookup that the descriptor leaves to the second pass must be one that pass may fill: not one that files the row, and not one a
        /// trigger policy may test, for both decide from the row as it is created. The writer asks the same again.</summary>
        private void CheckDeferred(MarkedNode at, TableDescriptor? table, string column)
        {
            if (table?.ParentLookups.Any(lookup => lookup.Deferred && lookup.Column == column) != true)
            {
                return;
            }

            if (DeferredColumnRule.Refuses(table.Table, column))
            {
                Error(at, $"The lookup '{column}' of the table '{table.Table}' waits for the second pass, and only the first pass may fill it: it says what the record is filed under.",
                    BulkWriteCodes.DeferredColumnRefused);
            }
            else if (table.TriggerPolicy?.PolicyColumns.Contains(column, StringComparer.Ordinal) == true)
            {
                Error(at, $"The lookup '{column}' of the table '{table.Table}' waits for the second pass, and a trigger policy may test it.",
                    BulkWriteCodes.DeferredPolicyColumnRefused);
            }
        }

        /// <summary>A person's value is a contact: <c>user_ref</c> fills a lookup to the table of people, and needs the map.</summary>
        private void CheckUserRef(MarkedNode at, TableDescriptor? table, string column, bool hasUsers)
        {
            if (!hasUsers)
            {
                Error(at, "The function 'user_ref' needs the 'users' section, which the definition does not have.");
            }

            if (table is not null && table.Holds(column)
                && !table.ParentLookups.Any(lookup => lookup.Column == column && tables.Find(lookup.TargetTable) is { HoldsPeople: true }))
            {
                Error(at, $"The function 'user_ref' fills a lookup to a person, and the column '{column}' of the table '{table.Table}' is none.");
            }
        }

        /// <summary>A list made for another column would give a valid value with another meaning, which nothing later would notice.</summary>
        private void CheckCodeList(
            MarkedNode at, TransformRule rule, TableDescriptor? table, string column, Dictionary<string, CodeList> codeLists)
        {
            if (TransformValues.ConstantText(rule.Arguments, 1) is not { } name)
            {
                return; // the function has said so
            }

            if (!codeLists.TryGetValue(name, out var list))
            {
                Error(at, $"The definition has no code list '{name}'.");
                return;
            }

            if (table is null || !table.Holds(column))
            {
                return;
            }

            var fits = list.Target.Kind == CodeListKind.Choice
                ? list.Target.Table == table.Table && list.Target.Column == column
                : table.ParentLookups.Any(lookup => lookup.Reference && lookup.Column == column && lookup.TargetTable == list.Target.Table);
            if (!fits)
            {
                Error(at, $"The code list '{name}' is not for the column '{column}' of the table '{table.Table}'.");
            }
        }

        /// <summary>The order among entities of one table is the author's to state: the order of the file has no meaning.</summary>
        private void CheckOrder(MarkedNode node, Dictionary<string, MappingEntity> entities)
        {
            foreach (var same in entities.Values.Where(entity => entity.Table.Length > 0).GroupBy(entity => (entity.Table, entity.Order)).Where(group => group.Count() > 1))
            {
                foreach (var entity in same)
                {
                    Error(node.Get(entity.Name), $"Several entities fill the table '{entity.Table}' with the same 'order': {string.Join(", ", same.Select(other => other.Name).Order(StringComparer.Ordinal))}. Give each its own.");
                }
            }
        }

        private IEnumerable<MappingRelationship> Relationships(string childName, MarkedNode node, Dictionary<string, MappingEntity> entities)
        {
            var child = Named(node, childName, entities);
            foreach (var (lookup, relationship) in node.MembersOrNone)
            {
                var target = child is null ? null : tables.Find(child.Table)?.ParentLookups.FirstOrDefault(l => l.Column == lookup);
                if (target is not null && IsPrincipal(target.TargetTable))
                {
                    Error(relationship, $"The lookup '{lookup}' points at a user or a team, and no relationship fills one. {UseTheUsersMap}");
                    target = null;
                }
                else if (child is { Table.Length: > 0 } && target is not { Reference: false })
                {
                    Error(relationship, target is null
                        ? $"The table '{child.Table}' has no lookup '{lookup}' that a mapping may fill."
                        : $"The lookup '{lookup}' points at the reference table '{target.TargetTable}'; a code list fills it.");
                    target = null;
                }

                if (target is not null)
                {
                    CheckDeferred(relationship, tables.Find(child!.Table), lookup);
                }

                if (child?.Fields.Any(field => field.Column == lookup) == true)
                {
                    Error(relationship, $"The column '{lookup}' already has a rule in the entity '{childName}'.");
                }

                var parentName = relationship.Get("parent");
                var parent = parentName.Text is { } named ? Named(parentName, named, entities) : null;
                if (parent is { Table.Length: > 0 } && target is not null && parent.Table != target.TargetTable)
                {
                    Error(parentName, $"The lookup '{lookup}' points at the table '{target.TargetTable}', and the entity '{parent.Name}' fills '{parent.Table}'.");
                }

                var matchOn = relationship.Get("matchOn");
                if (matchOn.Text is { } column && parent is not null && tables.Find(parent.Table) is { } parentTable)
                {
                    Column(matchOn, parentTable, column);
                }

                if (!matchOn.IsMissing && target is not null)
                {
                    CheckMatchOn(matchOn, child!, target);
                }

                if (Rule(relationship) is { } rule)
                {
                    CheckParentRule(relationship.Get("fn"), rule, matchOn, parent);
                    yield return new(childName, lookup, parentName.Text ?? string.Empty, matchOn.Text, rule);
                }
            }
        }

        /// <summary>
        /// A value that only looks like the right one must not choose who gets access: nobody is found by a name, an email or another column,
        /// and neither is the parent of a column that gives access (<see cref="RecordColumnSets.AccessConferringColumns"/>).
        /// </summary>
        private void CheckMatchOn(MarkedNode at, MappingEntity child, ParentLookup lookup)
        {
            if (tables.Find(lookup.TargetTable) is { HoldsPeople: true })
            {
                Error(at, $"The lookup '{lookup.Column}' points at a person, and nobody is found by the column of a record. {UseTheUsersMap}"
                    + " A relationship to the person's own record uses 'parent_key'.");
            }
            else if (RecordColumnSets.AccessConferringColumns.TryGetValue(child.Table, out var conferring)
                && conferring.Any(column => string.Equals(column.Column, lookup.Column, StringComparison.OrdinalIgnoreCase)))
            {
                Error(at, $"The lookup '{lookup.Column}' gives access to the record, so its parent is found by its source id only, with the function 'parent_key'.");
            }
        }

        private static bool IsPrincipal(string table) => DataversePrincipalRefExtensions.FromPrincipalTypeName(table) is not null;

        private void CheckParentRule(MarkedNode at, TransformRule rule, MarkedNode matchOn, MappingEntity? parent)
        {
            if (functions.Find(rule.Function) is CodeListFunction)
            {
                Error(at, "The function 'code_list' gives a code, not the name of a parent; it stands under 'fields'.");
                return;
            }

            if (functions.Find(rule.Function) is UserRefFunction)
            {
                Error(at, "The function 'user_ref' gives a person, not the name of a parent; it stands under 'fields'.");
                return;
            }

            if (functions.Find(rule.Function) is not { } function || function is ParentKeyFunction != matchOn.IsMissing)
            {
                Error(at, "A parent is found by its source id with the function 'parent_key', or by the column 'matchOn' names with another function.");
                return;
            }

            // The parent's key and the child's are one computation: another number of values, or another constant, never meets.
            if (matchOn.IsMissing && parent?.Fields.FirstOrDefault(field => field.Column == LandingColumns.SourceId)?.Rule is { Arguments: { Count: > 0 } key }
                && (key.Count != rule.Arguments.Count || key.Zip(rule.Arguments).Any(pair => pair.First.IsConstant && !Equals(pair.First, pair.Second))))
            {
                Error(at, $"The values do not match the key of the entity '{parent.Name}': it is made of {key.Count} value(s), and a constant among them must stand here in the same place.");
            }
        }

        /// <summary>The rule <paramref name="node"/> states, or null when it cannot be used.</summary>
        private TransformRule? Rule(MarkedNode node) =>
            node.Get("fn").Text is { } function && node.Get("args").Items is { } arguments
                ? Checked(node.Get("fn"), new TransformRule(function, [.. arguments.Select(Argument)]), node.Get("args"))
                : null;

        private static TransformArgument Argument(MarkedNode node) =>
            node.Members is null ? new TransformArgument(Text(node), null)
            : node.Get("const") is { Items: { } items } ? new TransformArgument(null, items.Select(item => item.Value).ToList())
            : new TransformArgument(null, node.Get("const").Value);

        private TransformRule? Checked(MarkedNode at, TransformRule rule, MarkedNode? argumentsAt = null)
        {
            if (functions.Find(rule.Function) is not { } function)
            {
                Error(at, $"There is no function '{rule.Function}'. The functions are {string.Join(", ", functions.Names)}.");
                return null;
            }

            var count = rule.Arguments.Count;
            if (count < function.MinArguments || count > function.MaxArguments)
            {
                var takes = function.MaxArguments is not { } most ? $"at least {function.MinArguments}"
                    : most == function.MinArguments ? $"{most}" : $"{function.MinArguments} to {most}";
                Error(argumentsAt ?? at, $"The function '{rule.Function}' takes {takes} argument(s), and {count} are given.");
                return null;
            }

            foreach (var reason in function.CheckArguments(rule.Arguments))
            {
                Error(argumentsAt ?? at, $"The function '{rule.Function}': {reason}.");
            }

            return rule;
        }

        private CodeList List(string name, MarkedNode node)
        {
            var target = node.Get("target");
            var kind = target.Get("kind").Text == "reference" ? CodeListKind.Reference : CodeListKind.Choice;
            var table = target.Get("table");
            var column = target.Get(kind == CodeListKind.Reference ? "matchColumn" : "column");
            if (kind == CodeListKind.Reference)
            {
                if (table.Text is { } principal && IsPrincipal(principal))
                {
                    Error(table, $"A code list names no user and no team. {UseTheUsersMap}");
                }
                else if (table.Text is { } reference && !tables.All.SelectMany(t => t.ParentLookups).Any(l => l.Reference && l.TargetTable == reference))
                {
                    Error(table, $"No lookup of a table the job loads points at a reference table '{reference}'.");
                }
            }
            else if (!table.IsMissing && Table(table, table.Text) is { } descriptor && column.Text is { } choice)
            {
                Column(column, descriptor, choice);
            }

            var ignoreCase = node.Get("ignoreCase").Value is true;
            var values = new Dictionary<string, object>(CodeList.KeyComparer(ignoreCase));
            var lines = new Dictionary<string, int>(CodeList.KeyComparer(ignoreCase));
            foreach (var (source, value) in node.Get("values").MembersOrNone)
            {
                CheckTrimmed(value, source);
                if (source.Length == 0)
                {
                    Error(value, "A code list has no entry for the empty text: a row without a value gets no code and no default.");
                }

                if (!lines.TryAdd(source, value.Line))
                {
                    Error(value, $"This source value is the one on line {lines[source]} in another case, and the list has 'ignoreCase: true'.");
                }
                else if (value.Value is { } code)
                {
                    values.Add(source, code);
                }
            }

            return new CodeList
            {
                Name = name,
                Target = new(kind, Text(table), Text(column)),
                Values = values,
                Default = node.Get("default").Value,
                IgnoreCase = ignoreCase,
            };
        }

        /// <summary>The values of a filter, which a row's value is compared with after trimming.</summary>
        private IReadOnlyList<string>? Compared(MarkedNode node)
        {
            foreach (var item in node.ItemsOrNone)
            {
                CheckTrimmed(item, Text(item));
            }

            return Texts(node);
        }

        private void CheckTrimmed(MarkedNode at, string text)
        {
            if (text.Length != text.Trim().Length)
            {
                Error(at, "This source value has white space around it, and a row's value is compared without, so it would never match.");
            }
        }

        private UsersMap Users(MarkedNode node, Dictionary<string, MappingEntity> entities)
        {
            var departed = node.Get("departedPolicy");
            var placeholder = departed.Get("upn").Text;
            CheckUpn(departed.Get("upn"));
            // The enum's name is the policy's kind as the file writes it.
            var departedToContact = string.Equals(departed.Get("kind").Text, nameof(MappedUserKind.Contact), StringComparison.OrdinalIgnoreCase);
            var map = new Dictionary<string, MappedUser>(StringComparer.OrdinalIgnoreCase);
            var lines = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, user) in node.Get("map").MembersOrNone)
            {
                if (name.Length == 0)
                {
                    Error(user, "A user name is not empty: a row without a user has no person.");
                }
                else if (name.Length != name.Trim().Length)
                {
                    Error(user, "This user name has white space around it, and a row's value is compared without, so it would never match.");
                }

                if (!lines.TryAdd(name, user.Line))
                {
                    Error(user, $"This user name is the one on line {lines[name]} in another case, and user names are compared without regard to case.");
                }
                else
                {
                    map.Add(name, User(user, departedToContact));
                }
            }

            var creators = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (entity, column) in node.Get("creators").MembersOrNone)
            {
                Named(column, entity, entities);
                creators[entity] = Text(column);
            }

            return new(map, new DepartedPolicy(placeholder), creators);
        }

        /// <summary>A name the person-answers route would refuse, and the whole map with it. White space around it is dropped.</summary>
        private void CheckUpn(MarkedNode upn)
        {
            if (upn.Text is { Length: > 0 } text && !PersonAnswersContract.IsUpn(text.Trim()))
            {
                Error(upn, $"This is no user principal name: it is blank, has a control character or more than {PersonAnswersContract.MaxUpnLength} characters.");
            }
        }

        /// <summary>One entry of the map. The schema ties the members to the kind.</summary>
        private MappedUser User(MarkedNode node, bool departedToContact)
        {
            // The enum's names are the kinds as the file writes them, without regard to case.
            var kind = Enum.TryParse<MappedUserKind>(node.Get("kind").Text, ignoreCase: true, out var stated) ? stated : MappedUserKind.SystemUser;
            if (kind == MappedUserKind.SystemUser)
            {
                CheckUpn(node.Get("upn"));
                return new(kind, Text(node.Get("upn")));
            }

            var sourceKey = node.Get("sourceKey");
            if (sourceKey.IsMissing)
            {
                if (kind == MappedUserKind.Departed && departedToContact)
                {
                    Error(node, "The departed policy gives a contact, so this departed user needs a 'sourceKey'.");
                }

                return new(kind, null);
            }

            // The same computation as the contact's own 'source_key' rule, so nobody writes a hash.
            IReadOnlyList<object?> values = sourceKey.Items is { } items ? [.. items.Select(item => item.Value)] : [sourceKey.Value];
            var key = values.Count == 0 ? null : SourceKeyFunction.KeyOf(values);
            if (key is null && values.Count > 0) // the schema refuses a list of no values
            {
                Error(sourceKey, "A value of the contact's source key is missing or blank, so no contact has that key.");
            }

            return new(kind, key);
        }

        private EntityQuality Quality(string entityName, MarkedNode node, Dictionary<string, MappingEntity> entities, MarkedNode relationships)
        {
            var entity = Named(node, entityName, entities);
            var descriptor = entity is null ? null : tables.Find(entity.Table);
            // A mapped row has these columns and no other: what the load sets itself is in no descriptor.
            HashSet<string> filled =
            [
                .. entity?.Fields.Select(field => field.Column) ?? [],
                .. relationships.Get(entityName).MembersOrNone.Select(member => member.Key),
            ];
            var checks = node.Get("rules").MembersOrNone
                .Select(check => new QualityCheck(check.Key, Text(check.Value.Get("rule")), Texts(check.Value.Get("args")) ?? [])).ToList();
            foreach (var check in checks.Where(check => check.Rule.Length > 0))
            {
                var at = node.Get("rules").Get(check.Name);
                if (qualityRules.Find(check.Rule) is not { } rule)
                {
                    Error(at.Get("rule"), $"There is no quality rule '{check.Rule}'. The rules are: {string.Join(", ", qualityRules.Names)}.");
                }
                else if (descriptor is not null)
                {
                    foreach (var reason in rule.CheckArguments(descriptor, check.Arguments))
                    {
                        Error(at.Get("args"), $"The quality rule '{check.Rule}': {reason}.");
                    }

                    foreach (var column in rule.ColumnsOf(check.Arguments).Where(column => descriptor.Holds(column) && !filled.Contains(column)))
                    {
                        Error(at.Get("args"), $"The quality rule '{check.Rule}': the entity '{entityName}' fills no column '{column}'.");
                    }
                }
            }

            foreach (var column in node.Get("dedupe").MembersOrNone.SelectMany(key => key.Value.Get("key").ItemsOrNone).Where(_ => descriptor is not null))
            {
                Column(column, descriptor!, Text(column));
            }

            foreach (var onMatch in node.Get("dedupe").MembersOrNone.Select(key => key.Value.Get("againstDataverse"))
                .Where(onMatch => onMatch.Text == "update" && descriptor is not null && RecordInvariants.NeverUpdatedByAMatch.Contains(descriptor.Table)))
            {
                Error(onMatch, $"A load never updates a record of the table '{descriptor!.Table}' because a row matches it: 'againstDataverse' is 'skip' or 'flag' here.",
                    BulkWriteCodes.MatchUpdateRefused);
            }

            return new(
                node.Get("allOrNothing").Value is true,
                [.. checks.OrderBy(check => check.Name, StringComparer.Ordinal)],
                [.. node.Get("dedupe").MembersOrNone.OrderBy(key => key.Key, StringComparer.Ordinal).Select(key => new DedupeKey(
                    key.Key,
                    Texts(key.Value.Get("key")) ?? [],
                    key.Value.Get("withinSource").Text switch { "keepFirst" => SourceDuplicate.KeepFirst, "keepLast" => SourceDuplicate.KeepLast, _ => SourceDuplicate.Flag },
                    key.Value.Get("againstDataverse").Text switch { "update" => ExistingDuplicate.Update, "skip" => ExistingDuplicate.Skip, _ => ExistingDuplicate.Flag }))]);
        }

        private TableDescriptor? Table(MarkedNode at, string? table)
        {
            if (table is not null && tables.Find(table) is { } descriptor)
            {
                return descriptor;
            }

            if (table is not null)
            {
                Error(at, $"The job loads no table '{table}'. The tables are {string.Join(", ", tables.Tables)}.");
            }

            return null;
        }

        private void Column(MarkedNode at, TableDescriptor table, string column)
        {
            if (!table.Holds(column))
            {
                Error(at, $"The table '{table.Table}' has no column '{column}' that a mapping may fill.");
            }
        }

        private MappingEntity? Named(MarkedNode at, string name, Dictionary<string, MappingEntity> entities)
        {
            if (!entities.TryGetValue(name, out var entity))
            {
                Error(at, $"The definition has no entity '{name}'.");
            }

            return entity;
        }

        private void Error(MarkedNode at, string reason, string? code = null) => errors.Add(new(at.Line, reason, code));

        private static string Text(MarkedNode node) => node.Text ?? string.Empty;

        private static IReadOnlyList<string>? Texts(MarkedNode node) => node.Items?.Select(Text).ToList();
    }
}
