            modelBuilder.Entity("AIMS.Entities.RefundObligation", b =>
                {
                    b.Property<long>("RefundObligationId")
                        .ValueGeneratedOnAdd()
                        .HasColumnType("bigint");

                    SqlServerPropertyBuilderExtensions.UseIdentityColumn(b.Property<long>("RefundObligationId"));

                    b.Property<decimal>("Amount").HasColumnType("decimal(18, 2)");
                    b.Property<long>("CustomerId").HasColumnType("bigint");
                    b.Property<Guid>("CreatedByUserId").HasColumnType("uniqueidentifier");
                    b.Property<DateTime>("CreatedUtc").HasColumnType("datetime2");
                    b.Property<string>("CurrencyCode").IsRequired().HasColumnType("nvarchar(max)");
                    b.Property<string>("Reason").IsRequired().HasColumnType("nvarchar(max)");
                    b.Property<string>("ResolutionReference").HasColumnType("nvarchar(max)");
                    b.Property<DateTime?>("ResolvedUtc").HasColumnType("datetime2");
                    b.Property<long>("SourceDocumentId").HasColumnType("bigint");
                    b.Property<string>("Status").IsRequired().HasColumnType("nvarchar(max)");
                    b.HasKey("RefundObligationId");
                    b.HasIndex("CreatedByUserId");
                    b.HasIndex("CustomerId");
                    b.HasIndex("SourceDocumentId").IsUnique();
                    b.ToTable("RefundObligation", "ss");
                });

