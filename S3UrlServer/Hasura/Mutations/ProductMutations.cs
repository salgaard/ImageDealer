namespace S3UrlServer.Hasura.Mutations
{
    public static class ProductMutations
    {
        public const string InsertProduct = @"
            mutation InsertProduct(
              $lane: smallint!,
              $cavity: smallint!,
              $time: timestamptz!,
              $order_id: bigint,
              $product_type_id: bigint,
              $order_name: String,
              $product_type_name: String,
              $failed: Boolean!,
              $ejected: Boolean,
              $production_time_sec: Float,
              $data: jsonb,
              $images: [String!]
            ) {
              insert_products(
                objects: {
                  lane: $lane,
                  cavity: $cavity,
                  time: $time,
                  order_id: $order_id,
                  product_type_id: $product_type_id,
                  order_name: $order_name,
                  product_type_name: $product_type_name,
                  failed: $failed,
                  ejected: $ejected,
                  production_time_sec: $production_time_sec,
                  data: $data,
                  images: $images
                },
                on_conflict: {
                  constraint: products_pkey,
                  update_columns: []
                }
              ) {
                affected_rows
                returning {
                  customer_id
                  line_id
                  lane
                  cavity
                  time
                  order_id
                  product_type_id
                  order_name
                  product_type_name
                  failed
                  ejected
                  production_time_sec
                  data
                  images
                  flaws
                }
              }
            }";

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