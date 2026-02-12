namespace S3UrlServer.Hasura.GraphQL
{
    public class HasuraException : Exception
    {
        public List<GraphQLError>? GraphQLErrors { get; }

        public HasuraException(string message) : base(message) { }

        public HasuraException(string message, List<GraphQLError> errors) : base(message)
        {
            GraphQLErrors = errors;
        }
    }
}