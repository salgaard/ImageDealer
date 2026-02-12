namespace S3UrlServer.Hasura.Mutations
{
    public static class ProductMutations
    {
        public const string UpdateProductImages = @"
            mutation UpdateProductImages(
              $customer_id: Int!,
              $line_id: Int!,
              $lane: smallint!,
              $cavity: smallint!,
              $time: timestamptz!,
              $images: [String!]
            ) {
              update_products(
                where: {
                  customer_id: { _eq: $customer_id },
                  line_id: { _eq: $line_id },
                  lane: { _eq: $lane },
                  cavity: { _eq: $cavity },
                  time: { _eq: $time }
                },
                _set: { images: $images }
              ) {
                affected_rows
                returning {
                  customer_id
                  line_id
                  lane
                  cavity
                  time
                  images
                }
              }
            }";
    }
}